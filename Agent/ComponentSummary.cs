using System;
using System.Collections.Generic;
using System.Linq;
namespace HardwareAgent
{
    public static class ComponentSummary
    {
        public static string DisplayName(Component component)
        {
            string name = component.Name ?? "";
            // Presentation only: keep full hardware names and IDs in telemetry/diagnostics.
            if (name.StartsWith("HWiNFO • ", StringComparison.Ordinal)) {
                int separator = name.LastIndexOf(" • ", StringComparison.Ordinal);
                if (separator >= 0) name = name.Substring(separator + 3);
            } else if (name.StartsWith("HP WMI • ", StringComparison.Ordinal)) name = name.Substring(9);
            name = name.Replace("\r", " ").Replace("\n", " ").Trim();
            return name.Length > 56 ? name.Substring(0, 55) + "…" : name;
        }
        public static List<Metric> Relevant(Component c) => c.Metrics.Where(m => m.Unit == "°C" || m.Unit == "RPM" ||
            m.Id == "reported_uncorrectable" || m.Id == "program_failures" || m.Id == "erase_failures" || m.Id == "end_to_end_errors" || m.Id == "attribute_failure" ||
            m.Id == "smart_health" || m.Id.Contains("sectors") || m.Id == "critical_warning" ||
            m.Id == "spare_below_threshold" || m.Id == "media_errors" || m.Id == "crc_errors" ||
            m.Id == "grown_defects" || m.Id == "wear_used_percent" || m.Id == "unavailable").ToList();
        public static HealthState State(Component c)
        {
            var relevant = Relevant(c);
            if (relevant.Any(m => m.State == HealthState.Fail)) return HealthState.Fail;
            if (relevant.Any(m => m.State == HealthState.Attention)) return HealthState.Attention;
            // Only actual available readings contribute; missing optional sensors stay diagnostic.
            var required = relevant.Where(m => m.Value.HasValue && m.State != HealthState.NoData).ToList();
            if (required.Count == 0) return HealthState.NoData;
            return HealthState.OK;
        }
        public static double? Temperature(Component c)
        {
            var values = c.Metrics.Where(m => m.Unit == "°C" && m.Value.HasValue && m.State != HealthState.NoData).Select(m => m.Value.Value).ToList();
            return values.Count == 0 ? (double?)null : values.Max();
        }
        public static double? CpuLoad(Component c) => c.Kind == "cpu" ? c.Metrics.FirstOrDefault(m => (m.Name ?? "").Equals("CPU Total", StringComparison.OrdinalIgnoreCase) && m.Value.HasValue && m.State != HealthState.NoData)?.Value : null;
        public static double? HealthPercent(Component c)
        {
            if (c.Smart == null || !c.Smart.HealthPercent.HasValue) return null;
            var wear = c.Metrics.FirstOrDefault(m => m.Id == "wear_used_percent");
            return wear == null || wear.State == HealthState.NoData ? null : c.Smart.HealthPercent;
        }
    }
}