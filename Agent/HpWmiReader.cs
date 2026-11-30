using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace HardwareAgent
{
    // Pure parser, shared by the Windows WMI reader and regression tests.
    public static class HpWmiFanParser
    {
        private static object Get(IDictionary<string, object> row, string key)
        {
            object value; return row.TryGetValue(key, out value) ? value : null;
        }
        private static string Text(IDictionary<string, object> row, string key) => Convert.ToString(Get(row, key), CultureInfo.InvariantCulture) ?? "";
        private static double? Number(IDictionary<string, object> row, string key)
        {
            object raw = Get(row, key); if (raw == null) return null;
            try { double n = Convert.ToDouble(raw, CultureInfo.InvariantCulture); return double.IsNaN(n) || double.IsInfinity(n) ? (double?)null : n; }
            catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException) { return null; }
        }
        public static Component Parse(IDictionary<string, object> row, DateTime now)
        {
            // HP uses CIM Air Flow (12), revolutions (19), rate none (0), for fan RPM.
            if (Number(row, "SensorType") != 12 || Number(row, "BaseUnits") != 19) return null;
            string name = Text(row, "Name").Trim(), instance = Text(row, "InstanceName").Trim();
            if (instance.Length == 0) instance = name;
            if (instance.Length == 0) return null;
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(instance.ToUpperInvariant()))).Replace("-", "").ToLowerInvariant();
            string state = Text(row, "CurrentState").Trim();
            double? op = Number(row, "OperationalStatus"), raw = Number(row, "CurrentReading"), modifier = Number(row, "UnitModifier"), rate = Number(row, "RateUnits");
            bool absent = state.Equals("Not Present", StringComparison.OrdinalIgnoreCase) || op == 12;
            bool inactive = Get(row, "Active") != null && Text(row, "Active").Equals("False", StringComparison.OrdinalIgnoreCase);
            bool stalled = state.Equals("Stalled", StringComparison.OrdinalIgnoreCase);
            string reason = null;
            if (absent) reason = ProstoDesk.UiText.T("HP WMI: вентилятор не встановлений (Not Present)");
            else if (inactive) reason = ProstoDesk.UiText.T("HP WMI: датчик неактивний");
            else if (op != 2 && op != 3 && !stalled) reason = ProstoDesk.UiText.T("HP WMI: стан датчика не дозволяє довіряти RPM (") + state + ")";
            else if (rate.HasValue && rate != 0) reason = ProstoDesk.UiText.T("HP WMI: непідтримувана одиниця швидкості");
            else if (!raw.HasValue || raw < 0 || !modifier.HasValue || modifier < -12 || modifier > 12 || modifier.Value != Math.Truncate(modifier.Value)) reason = ProstoDesk.UiText.T("HP WMI: недійсний показник RPM");
            double? rpm = reason == null ? raw * Math.Pow(10, modifier.Value) : null;
            if (rpm.HasValue && (double.IsInfinity(rpm.Value) || double.IsNaN(rpm.Value))) { rpm = null; reason = ProstoDesk.UiText.T("HP WMI: недійсний показник RPM"); }
            if (name.Length == 0) name = "Fan";
            string label = "HP WMI • " + name + (absent ? ProstoDesk.UiText.T(" (не встановлений)") : "");
            if (label.Length > 256) label = label.Substring(0, 256);
            return new Component { Id = "fan:hp-wmi:" + hash, Kind = "board", Name = label,
                Fan = new FanInfo { CpuCooling = name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 },
                Metrics = new List<Metric> { new Metric { Id = "fan_rpm", Name = name.Length > 256 ? name.Substring(0, 256) : name, Unit = "RPM", Value = rpm, ObservedUtc = now, UnavailableReason = reason } } };
        }
    }

    internal sealed class HpWmiReader
    {
        private const string Namespace = @"root\HP\InstrumentedBIOS";
        private static readonly string[] Fields = { "Name", "InstanceName", "SensorType", "BaseUnits", "CurrentReading", "UnitModifier", "RateUnits", "CurrentState", "OperationalStatus", "Active" };
        private DateTime retryAfter;
        private string selectedClass;
        public string Diagnostic { get; private set; } = ProstoDesk.UiText.T("HP WMI: ще не перевірено");
        public string Report { get; private set; } = "";
        public List<Component> Read(DateTime now)
        {
            if (now < retryAfter) return new List<Component>();
            var lines = new StringBuilder();
            try
            {
                var scope = new ManagementScope(Namespace, new ConnectionOptions { Timeout = TimeSpan.FromSeconds(3) });
                scope.Connect();
                var classes = selectedClass == null ? new[] { "HPBIOS_BIOSNumericSensor", "HP_BIOSNumericSensor" } : new[] { selectedClass };
                foreach (string cls in classes)
                {
                    try
                    {
                        var rows = new List<Component>();
                        var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(3), ReturnImmediately = true };
                        using (var search = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM " + cls), options))
                        using (var results = search.Get())
                        {
                            int count = 0;
                            foreach (ManagementBaseObject sensor in results)
                            using (sensor)
                            {
                                count++;
                                var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                                foreach (var property in sensor.Properties) if (Fields.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) row[property.Name] = property.Value;
                                lines.AppendLine(cls + ": " + string.Join("; ", row.Select(p => p.Key + "=" + Convert.ToString(p.Value, CultureInfo.InvariantCulture))));
                                var parsed = HpWmiFanParser.Parse(row, now); if (parsed != null) rows.Add(parsed);
                            }
                            if (count == 0 && selectedClass == null) continue;
                        }
                        selectedClass = cls;
                        // The alternate class can return the same concrete instances: use one successful class only.
                        rows = ComponentDeduplicator.Merge(rows);
                        Diagnostic = ProstoDesk.UiText.T("HP WMI: вентиляторів ") + rows.Count + ProstoDesk.UiText.T(", з RPM ") + rows.Count(c => c.Metrics.Any(m => m.Value.HasValue));
                        Report = lines.ToString();
                        return rows;
                    }
                    catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidClass || ex.ErrorCode == ManagementStatus.NotFound)
                    { lines.AppendLine(cls + ": " + ex.ErrorCode); }
                }
                Diagnostic = ProstoDesk.UiText.T("HP WMI: клас датчиків відсутній");
            }
            catch (Exception ex)
            {
                Diagnostic = ProstoDesk.UiText.T("HP WMI недоступний: ") + ex.Message;
                lines.AppendLine(ex.GetType().Name + ": " + ex.Message);
                selectedClass = null;
            }
            selectedClass = null;
            Report = lines.ToString(); retryAfter = now.AddMinutes(1);
            return new List<Component>();
        }
    }
}