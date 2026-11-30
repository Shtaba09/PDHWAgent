using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace HardwareAgent
{
    // Producer replaces the pending snapshot instead of allocating queued UI delegates.
    public sealed class LatestSnapshot<T> where T : class
    {
        private T current;
        public void Publish(T value) { Interlocked.Exchange(ref current, value); }
        public T Take() => Interlocked.Exchange(ref current, null);
    }
    public sealed class ComponentCatalogCache
    {
        private sealed class Entry { public Component Metadata; public DateTime Seen; }
        private readonly Dictionary<string, Entry> items = new Dictionary<string, Entry>();
        private readonly int limit;
        public int Count => items.Count;
        public ComponentCatalogCache(int limit = 2048) { if (limit < 1) throw new ArgumentOutOfRangeException(nameof(limit)); this.limit = limit; }
        public void AddUnavailable(List<Component> current, IEnumerable<string> configured, DateTime now)
        {
            var present = new HashSet<string>(current.Select(c => c.Id));
            var pinned = new HashSet<string>(configured);
            foreach (var c in current)
            {
                // Never retain cached SMART JSON, attributes or metric histories.
                items[c.Id] = new Entry { Seen = now, Metadata = new Component { Id = c.Id, Name = c.Name, Kind = c.Kind, Serial = c.Serial,
                    Fan = c.Fan == null ? null : new FanInfo { CpuCooling = c.Fan.CpuCooling, CriticalAfterSeconds = c.Fan.CriticalAfterSeconds } } };
            }
            foreach (var key in items.Where(p => !present.Contains(p.Key) && !pinned.Contains(p.Key) && now - p.Value.Seen > TimeSpan.FromMinutes(30)).Select(p => p.Key).ToArray()) items.Remove(key);
            foreach (var key in items.Where(p => !pinned.Contains(p.Key)).OrderBy(p => present.Contains(p.Key) ? 1 : 0).ThenBy(p => p.Value.Seen).Select(p => p.Key).Take(Math.Max(0, items.Count - limit)).ToArray()) items.Remove(key);
            foreach (var entry in items.Values.Where(e => !present.Contains(e.Metadata.Id)))
            {
                var old = entry.Metadata;
                var absent = new Component { Id = old.Id, Name = old.Name, Kind = old.Kind, Serial = old.Serial, Fan = old.Fan };
                SmartParser.Add(absent, old.Fan != null ? "fan_rpm" : old.Kind == "disk" ? "smart_health" : "temperature", ProstoDesk.UiText.T("Компонент зараз недоступний"), old.Fan != null ? "RPM" : old.Kind == "disk" ? "" : "°C", null, now);
                current.Add(absent);
            }
        }
    }
}

namespace HardwareAgent
{
    public static class SensorSourceSelection
    {
        // Preserve one legacy CPU/GPU checkbox without probing native providers.
        // Never guess fan identities or assign one of several physical GPUs.
        public static List<Component> Project(List<Component> readings, AgentSettings settings)
        {
            var result = new List<Component>(readings);
            if (!settings.SelectionConfigured) return result;
            foreach (string kind in new[] { "cpu", "gpu" })
            {
                var oldIds = settings.EnabledComponents.Where(id => id.StartsWith("sensor:/", StringComparison.Ordinal) &&
                    (kind == "cpu" ? id.StartsWith("sensor:/intelcpu/", StringComparison.Ordinal) || id.StartsWith("sensor:/amdcpu/", StringComparison.Ordinal) : id.StartsWith("sensor:/gpu-", StringComparison.Ordinal))).Distinct().ToArray();
                var group = readings.Where(c => c.Kind == kind && c.Fan == null).ToList();
                if (oldIds.Length != 1 || group.Count == 0 || group.Sum(c => c.Metrics.Count) > 256 || group.Any(c => settings.EnabledComponents.Contains(c.Id))) continue;
                // Different HWiNFO sensor identities can represent separate GPU adapters.
                if (kind == "gpu" && group.Select(c => c.Id.Substring(0, c.Id.LastIndexOf(':'))).Distinct().Count() != 1) continue;
                var combined = new Component { Id = oldIds[0], Kind = kind, Name = kind == "cpu" ? "CPU • HWiNFO" : "GPU • HWiNFO" };
                foreach (var c in group)
                    foreach (var m in c.Metrics)
                        combined.Metrics.Add(new Metric { Id = c.Id, Name = m.Name, Unit = m.Unit, Value = m.Value, ObservedUtc = m.ObservedUtc, UnavailableReason = m.UnavailableReason });
                result.RemoveAll(c => group.Contains(c)); result.Add(combined);
            }
            return result;
        }
    }
    public static class BoundedText
    {
        // Drain the pipe even after reaching the cap, so the child cannot deadlock on stdout.
        public static async System.Threading.Tasks.Task<string> ReadAsync(System.IO.TextReader reader, int maximum)
        {
            if (maximum < 0) throw new ArgumentOutOfRangeException(nameof(maximum));
            var text = new System.Text.StringBuilder(); var buffer = new char[4096]; bool overflow = false; int count;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                int keep = Math.Min(count, maximum - text.Length);
                if (keep > 0) text.Append(buffer, 0, keep);
                if (keep != count) overflow = true;
            }
            if (overflow) throw new System.IO.InvalidDataException(ProstoDesk.UiText.T("Відповідь процесу перевищила дозволений розмір"));
            return text.ToString();
        }
    }
}