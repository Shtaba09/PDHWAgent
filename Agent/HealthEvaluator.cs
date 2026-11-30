using System;
using System.Collections.Generic;
using System.Linq;
namespace HardwareAgent
{
    public sealed class HealthEvaluator
    {
        private readonly Dictionary<string, DateTime> hotSince = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, bool> failed = new Dictionary<string, bool>();
        private readonly Dictionary<string, double> counters;
        private readonly Dictionary<string, Metric> lastCounterResult = new Dictionary<string, Metric>();
        private readonly MonitorHistory history;
        public HealthEvaluator(Dictionary<string, double> counters) : this(counters, new MonitorHistory()) { }
        public HealthEvaluator(Dictionary<string, double> counters, MonitorHistory history) { this.counters = counters; this.history = history; }
        public void Evaluate(Component component, ServerPolicy policy, DateTime now)
        {
            foreach (Metric m in component.Metrics)
            {
                string key = component.Id + "/" + m.Id;
                m.State = HealthState.NoData; m.Reason = m.UnavailableReason ?? ProstoDesk.UiText.T("Дані недоступні");
                if (component.Fan != null && m.Unit == "RPM") { EvaluateFan(component, m, key, now); continue; }
                if (!m.Value.HasValue || double.IsNaN(m.Value.Value) || double.IsInfinity(m.Value.Value)) continue;
                if ((now - m.ObservedUtc).TotalSeconds > (component.Kind == "disk" ? 660 : 30) || m.ObservedUtc > now.AddSeconds(5)) { m.Reason = ProstoDesk.UiText.T("Застарілі дані"); continue; }
                double v = m.Value.Value;
                m.State = HealthState.OK; m.Reason = ProstoDesk.UiText.T("У межах правил");
                if (m.Id == "smart_health") { if (v == 0) Fail(m, ProstoDesk.UiText.T("SMART повідомляє про критичний стан")); continue; }
                if (m.Id == "spare_below_threshold" && v == 1) { Fail(m, ProstoDesk.UiText.T("Резерв NVMe нижче порога виробника")); continue; }
                if (m.Id == "critical_warning" && v != 0) { Fail(m, ProstoDesk.UiText.T("Критичне попередження NVMe: ") + v); continue; }
                if ((m.Id == "pending_sectors" || m.Id == "uncorrectable_sectors" || m.Id == "media_errors" || m.Id == "reported_uncorrectable" || m.Id == "program_failures" || m.Id == "erase_failures" || m.Id == "end_to_end_errors" || m.Id == "attribute_failure") && v > 0) { Fail(m, ProstoDesk.UiText.T("Критична помилка SMART: ") + m.Name); continue; }
                if (m.Id == "crc_errors")
                {
                    CrcHistory crc;
                    if (!history.Crc.TryGetValue(key, out crc)) history.Crc[key] = crc = new CrcHistory { Value = v, ObservedUtc = m.ObservedUtc };
                    if (m.ObservedUtc > crc.ObservedUtc) { if (v > crc.Value) crc.LastIncreaseUtc = m.ObservedUtc; crc.Value = v; crc.ObservedUtc = m.ObservedUtc; }
                    if (crc.LastIncreaseUtc.HasValue && now - crc.LastIncreaseUtc.Value < TimeSpan.FromDays(7)) { m.State = HealthState.Attention; m.Reason = ProstoDesk.UiText.T("CRC зростав протягом останніх 7 діб"); }
                    else m.Reason = ProstoDesk.UiText.T("CRC стабільний; накопичене значення не є тривогою");
                    continue;
                }
                if (m.Id == "reallocated_sectors" || m.Id == "grown_defects")
                {
                    Metric cached;
                    if (lastCounterResult.TryGetValue(key, out cached) && cached.ObservedUtc == m.ObservedUtc)
                    { m.State = cached.State; m.Reason = cached.Reason; continue; }
                    double previous;
                    if (counters.TryGetValue(key, out previous) && v > previous)
                        Fail(m, ProstoDesk.UiText.T("Лічильник зріс: ") + previous + " → " + v);
                    else if (counters.ContainsKey(key) && v < counters[key]) { m.State = HealthState.Attention; m.Reason = ProstoDesk.UiText.T("Лічильник скинуто: ") + counters[key] + " → " + v; }
                    else if (v > 0) { m.State = HealthState.Attention; m.Reason = ProstoDesk.UiText.T("Зафіксовані помилки; перевірте історію"); }
                    // Only a valid observed number can establish a new baseline.
                    counters[key] = v;
                    lastCounterResult[key] = new Metric { ObservedUtc = m.ObservedUtc, State = m.State, Reason = m.Reason };
                    continue;
                }
                if (m.Unit != "°C" && m.Id != "wear_used_percent") continue;
                Threshold t;
                if (!policy.Thresholds.TryGetValue(key, out t) && !policy.Thresholds.TryGetValue(component.Kind + "/" + (m.Unit == "°C" ? "temperature" : m.Id), out t))
                {
                    t = m.Id == "wear_used_percent" ? new Threshold { Warning = 40, Critical = 80, HoldSeconds = 0, Hysteresis = 0 }
                        : component.Kind == "cpu" ? new Threshold { Warning = 80, Critical = 95 }
                        : component.Kind == "gpu" ? new Threshold { Warning = 80, Critical = 90 }
                        : component.Kind == "disk" ? new Threshold { Warning = 50, Critical = 60 }
                        : new Threshold { Warning = 75, Critical = 90 };
                }
                if (m.Id == "wear_used_percent")
                {
                    if (v > t.Critical) Fail(m, ProstoDesk.UiText.T("Залишковий ресурс SSD нижче ") + (100 - t.Critical) + "%");
                    else if (v > t.Warning) { m.State = HealthState.Attention; m.Reason = ProstoDesk.UiText.T("Залишковий ресурс SSD нижче ") + (100 - t.Warning) + "%"; }
                    continue;
                }
                bool wasFailed; failed.TryGetValue(key, out wasFailed);
                bool critical = v >= t.Critical || (wasFailed && v >= t.Critical - t.Hysteresis);
                if (critical)
                {
                    DateTime since;
                    if (!hotSince.TryGetValue(key, out since)) hotSince[key] = since = now;
                    if (wasFailed || (now - since).TotalSeconds >= t.HoldSeconds) { failed[key] = true; Fail(m, ProstoDesk.UiText.T("Перевищено критичний поріг ") + t.Critical + " " + m.Unit); }
                    else { m.State = HealthState.Attention; m.Reason = ProstoDesk.UiText.T("Перевищення; очікуємо ") + t.HoldSeconds + ProstoDesk.UiText.T(" с"); }
                }
                else
                {
                    hotSince.Remove(key); failed[key] = false;
                    if (v >= t.Warning) { m.State = HealthState.Attention; m.Reason = ProstoDesk.UiText.T("Перевищено поріг уваги ") + t.Warning + " " + m.Unit; }
                }
            }
        }
        public void RetainCurrentMetrics(IEnumerable<Component> components)
        {
            var active = new HashSet<string>(components.SelectMany(c => c.Metrics.Select(m => c.Id + "/" + m.Id)));
            foreach (var key in hotSince.Keys.Where(k => !active.Contains(k)).ToArray()) hotSince.Remove(key);
            foreach (var key in failed.Keys.Where(k => !active.Contains(k)).ToArray()) failed.Remove(key);
            foreach (var key in lastCounterResult.Keys.Where(k => !active.Contains(k)).ToArray()) lastCounterResult.Remove(key);
        }
        private void EvaluateFan(Component c, Metric m, string key, DateTime now)
        {
            FanHistory h;
            if (!history.Fans.TryGetValue(key, out h)) history.Fans[key] = h = new FanHistory();
            bool valid = m.Value.HasValue && !double.IsNaN(m.Value.Value) && !double.IsInfinity(m.Value.Value) && m.Value.Value >= 0 && now - m.ObservedUtc <= TimeSpan.FromSeconds(30) && m.ObservedUtc <= now.AddSeconds(5);
            if (!valid) { m.State = h.Latched >= HealthState.Attention ? h.Latched : HealthState.NoData; m.Reason = (m.UnavailableReason ?? ProstoDesk.UiText.T("Оберти недоступні")) + (h.Latched >= HealthState.Attention ? ProstoDesk.UiText.T("; збережено подію зупинки") : ""); return; }
            bool zero = m.Value.Value == 0;
            if (m.ObservedUtc > h.ObservedUtc)
            {
                double gap = (m.ObservedUtc - h.ObservedUtc).TotalSeconds;
                if (!zero) h.StoppedSeconds = 0;
                else if (h.WasZero && gap <= 30) h.StoppedSeconds += gap;
                h.ObservedUtc = m.ObservedUtc; h.WasZero = zero;
            }
            if (zero)
            {
                if (h.Latched < HealthState.Attention) h.Latched = HealthState.Attention;
                if (c.Fan.CpuCooling && h.StoppedSeconds >= c.Fan.CriticalAfterSeconds) h.Latched = HealthState.Fail;
            }
            m.State = h.Latched >= HealthState.Attention ? h.Latched : HealthState.OK;
            m.Reason = zero ? ProstoDesk.UiText.T("Вентилятор зупинений; підтверджено ") + (h.StoppedSeconds / 3600).ToString("0.00") + ProstoDesk.UiText.T(" год") : h.Latched >= HealthState.Attention ? ProstoDesk.UiText.T("Оберти відновилися; скиньте зафіксовану подію") : ProstoDesk.UiText.T("Вентилятор обертається");
        }
        private static void Fail(Metric m, string reason) { m.State = HealthState.Fail; m.Reason = reason; }
    }
}