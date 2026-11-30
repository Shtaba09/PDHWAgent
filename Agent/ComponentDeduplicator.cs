using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace HardwareAgent
{
    public static class ComponentDeduplicator
    {
        private static DateTime Latest(Component c) => c.Metrics.Count == 0 ? DateTime.MinValue : c.Metrics.Max(m => m.ObservedUtc);
        public static List<Component> Merge(IEnumerable<Component> components)
        {
            var result = new List<Component>();
            foreach (var group in components.GroupBy(c => c.Id, StringComparer.Ordinal))
            {
                var sources = group.OrderByDescending(Latest).ToList();
                if (sources.Count == 1 && sources[0].Metrics.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() == sources[0].Metrics.Count) { result.Add(sources[0]); continue; }
                var main = sources[0];
                var merged = new Component { Id = main.Id, Name = main.Name, Kind = main.Kind, Serial = main.Serial, Fan = main.Fan };
                merged.Metrics = sources.SelectMany(c => c.Metrics).GroupBy(m => m.Id, StringComparer.Ordinal)
                    .Select(g => g.OrderByDescending(m => m.Value.HasValue).ThenByDescending(m => m.ObservedUtc).ThenByDescending(m => m.State).First()).ToList();
                var reports = sources.Where(c => c.Smart != null).Select(c => c.Smart).ToList();
                if (reports.Count > 0)
                {
                    var report = reports.FirstOrDefault(r => r.Raw != null) ?? reports[0];
                    merged.Smart = new DiskSmartReport { HealthPercent = report.HealthPercent, HealthBasis = report.HealthBasis, Raw = report.Raw,
                        Attributes = reports.SelectMany(r => r.Attributes).GroupBy(a => a.Id).Select(g => g.First()).ToList() };
                    foreach (var raw in reports.SelectMany(r => new[] { r.Raw }.Concat(r.AlternateRawReports ?? new List<JObject>())))
                        if (raw != null && !JToken.DeepEquals(raw, merged.Smart.Raw) && !merged.Smart.AlternateRawReports.Any(r => JToken.DeepEquals(r, raw))) merged.Smart.AlternateRawReports.Add(raw);
                }
                result.Add(merged);
            }
            return result;
        }
    }
}