using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace HardwareAgent
{
    public static class SmartParser
    {
        public static Component Parse(JObject j, string path, DateTime utc)
        {
            string model = (string)(j["model_name"] ?? j["scsi_model_name"]) ?? path;
            string serial = ((string)j["serial_number"] ?? "").Trim();
            var c = new Component { Id = "disk:" + (serial.Length > 0 ? serial + ":" + model : path), Name = model, Serial = serial, Kind = "disk", Smart = new DiskSmartReport { Raw = (JObject)j.DeepClone() } };
            Add(c, "smart_health", "SMART", "", (j["smart_status"]?["passed"]?.Type == JTokenType.Boolean) ? ((bool)j["smart_status"]["passed"] ? 1.0 : 0.0) : (double?)null, utc);
            double? temp = Number(j["temperature"]?["current"]);
            var nvme = j["nvme_smart_health_information_log"];
            if (nvme != null)
            {
                double? raw = Number(nvme["temperature"]);
                if (!temp.HasValue && raw.HasValue) temp = raw > 200 ? raw - 273.15 : raw;
                Add(c, "critical_warning", ProstoDesk.UiText.T("Критичні попередження NVMe"), "", Number(nvme["critical_warning"]), utc);
                Add(c, "wear_used_percent", ProstoDesk.UiText.T("Використаний ресурс"), "%", Number(nvme["percentage_used"]), utc);
                Add(c, "media_errors", ProstoDesk.UiText.T("Помилки носія"), "", Number(nvme["media_errors"]), utc);
                Add(c, "available_spare", ProstoDesk.UiText.T("Резерв"), "%", Number(nvme["available_spare"]), utc);
                double? spare = Number(nvme["available_spare"]), spareThreshold = Number(nvme["available_spare_threshold"]);
                if (spare.HasValue && spareThreshold.HasValue) Add(c, "spare_below_threshold", ProstoDesk.UiText.T("Резерв нижче межі виробника"), "", spare < spareThreshold ? 1 : 0, utc);
            }
            else
            {
                Add(c, "wear_used_percent", ProstoDesk.UiText.T("Використаний ресурс"), "%", Number(j["endurance_used"]?["current_percent"]), utc);
                var table = j["ata_smart_attributes"]?["table"] as JArray;
                var map = new Dictionary<int, string> { { 5, "reallocated_sectors" }, { 197, "pending_sectors" }, { 198, "uncorrectable_sectors" }, { 199, "crc_errors" } };
                var names = new Dictionary<int, string> { { 5, ProstoDesk.UiText.T("Переназначені сектори") }, { 197, ProstoDesk.UiText.T("Нестабільні сектори") }, { 198, ProstoDesk.UiText.T("Невиправні сектори") }, { 199, ProstoDesk.UiText.T("Помилки інтерфейсу CRC") } };
                if (table != null) foreach (var attr in table)
                {
                    int id = (int?)attr["id"] ?? 0;
                    string name = (string)attr["name"] ?? "";
                    string canonical = new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
                    bool legacy = canonical.Length == 0;
                    if (map.ContainsKey(id) && (legacy ||
                        (id == 5 && canonical.Contains("reallocat")) ||
                        (id == 197 && (canonical.Contains("pendingsector") || canonical.Contains("pendingecc"))) ||
                        (id == 198 && canonical.Contains("uncorrect")) ||
                        (id == 199 && canonical.Contains("crc")))) Add(c, map[id], names[id], "", Number(attr["raw"]?["value"]), utc);
                    string criticalId = canonical.Contains("reporteduncorrect") ? "reported_uncorrectable"
                        : canonical.Contains("programfail") ? "program_failures"
                        : canonical.Contains("erasefail") ? "erase_failures"
                        : canonical.Contains("endtoend") ? "end_to_end_errors" : null;
                    if (criticalId != null) Add(c, criticalId, name, "", Number(attr["raw"]?["value"]), utc);
                    if (string.Equals((string)attr["when_failed"], "now", StringComparison.OrdinalIgnoreCase))
                        Add(c, "attribute_failure", ProstoDesk.UiText.T("SMART-порогова відмова: ") + name, "", 1, utc);
                }
                if (j["scsi_grown_defect_list"] != null) Add(c, "grown_defects", ProstoDesk.UiText.T("Дефекти SCSI"), "", Number(j["scsi_grown_defect_list"]), utc);
            }
            CaptureReport(c, j);
            Add(c, "temperature", ProstoDesk.UiText.T("Температура"), "°C", temp, utc);
            Add(c, "power_on_hours", ProstoDesk.UiText.T("Час роботи"), ProstoDesk.UiText.T("год"), Number(j["power_on_time"]?["hours"]), utc);
            return c;
        }
        private static void CaptureReport(Component c, JObject j)
        {
            var table = j["ata_smart_attributes"]?["table"] as JArray;
            if (table != null) foreach (var a in table)
                c.Smart.Attributes.Add(new SmartAttribute {
                    Id = (int?)a["id"] ?? 0, Name = (string)a["name"] ?? "",
                    Current = (int?)a["value"], Worst = (int?)a["worst"], Threshold = (int?)a["thresh"],
                    Raw = a["raw"]?["string"]?.ToString() ?? a["raw"]?["value"]?.ToString() ?? "",
                    WhenFailed = (string)a["when_failed"] ?? "", Flags = a["flags"]?.ToString(Newtonsoft.Json.Formatting.None) ?? ""
                });
            double? used = Number(j["nvme_smart_health_information_log"]?["percentage_used"])
                ?? Number(j["endurance_used"]?["current_percent"]);
            if (used.HasValue && used >= 0)
            {
                c.Smart.HealthPercent = Math.Max(0, Math.Min(100, 100 - used.Value));
                c.Smart.HealthBasis = ProstoDesk.UiText.T("Залишковий ресурс: 100 − використаний ресурс (SMART). Це не прогноз відмови.");
            }
            else
            {
                // Only explicit drive-database meanings; never guess by attribute number alone.
                var life = c.Smart.Attributes.FirstOrDefault(a =>
                    (a.Name == "SSD_Life_Left" || a.Name == "Remaining_Lifetime_Perc" || a.Name == "Percent_Lifetime_Remain") &&
                    a.Current.HasValue && a.Current.Value >= 0 && a.Current.Value <= 100);
                if (life != null)
                {
                    c.Smart.HealthPercent = life.Current.Value;
                    var wear = c.Metrics.FirstOrDefault(m => m.Id == "wear_used_percent");
                    if (wear != null && !wear.Value.HasValue) wear.Value = 100 - life.Current.Value;
                    c.Smart.HealthBasis = ProstoDesk.UiText.T("Нормалізований залишковий ресурс SMART: ") + life.Name + " (VALUE).";
                }
                else c.Smart.HealthBasis = ProstoDesk.UiText.T("Диск не повідомляє підтримуваний показник залишкового ресурсу. Використовується статус SMART без відсотка.");
            }
        }
        private static double? Number(JToken token)
        {
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)) return null;
            double v = (double)token; return double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : v;
        }
        internal static void Add(Component c, string id, string name, string unit, double? value, DateTime utc)
        { c.Metrics.Add(new Metric { Id = id, Name = name, Unit = unit, Value = value, ObservedUtc = utc }); }
    }
    internal sealed class SmartReader
    {
        public string Diagnostic { get; private set; } = "";
        private static string FindExecutable()
        {
            foreach (string path in new[] {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smartctl.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "smartctl.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "smartmontools", "bin", "smartctl.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "smartmontools", "bin", "smartctl.exe") })
                if (File.Exists(path)) return path;
            return null;
        }
        public async Task<List<Component>> Read(CancellationToken token)
        {
            string exe = FindExecutable();
            var result = new List<Component>();
            try
            {
                if (exe == null) throw new FileNotFoundException(ProstoDesk.UiText.T("Встановіть smartmontools або покладіть smartctl.exe поруч з HardwareAgent.exe. SMART недоступний."));
                string database = Path.Combine(Path.GetDirectoryName(exe), "drivedb.h");
                string databaseArgs = File.Exists(database) ? " -B " + Quote(database) : "";
                JObject scan = await Run(exe, "--scan-open -j" + databaseArgs, token);
                var devices = scan["devices"] as JArray;
                if (devices == null) throw new InvalidOperationException(ProstoDesk.UiText.T("smartctl не повернув список дисків"));
                foreach (var d in devices)
                {
                    token.ThrowIfCancellationRequested();
                    string path = (string)d["name"], type = (string)d["type"];
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    try
                    {
                        string args = "-x -j " + Quote(path) + databaseArgs + (string.IsNullOrEmpty(type) ? "" : " -d " + Quote(type));
                        result.Add(SmartParser.Parse(await Run(exe, args, token), path, DateTime.UtcNow));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        var missing = new Component { Id = "disk:" + path, Name = path, Kind = "disk" };
                        SmartParser.Add(missing, "smart_health", "SMART: " + ex.Message, "", null, DateTime.UtcNow); result.Add(missing);
                    }
                }
                Diagnostic = result.Count == 0 ? ProstoDesk.UiText.T("smartctl не виявив дисків; перевірте контролер/права") : "SMART: " + result.Count + ProstoDesk.UiText.T(" дисків");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Diagnostic = ex.Message; Storage.Log("SMART: " + ex.Message); }
            // Inventory remains visible when SMART is unavailable, including RAID/USB.
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT Model,SerialNumber,DeviceID FROM Win32_DiskDrive"))
                using (var found = search.Get()) foreach (ManagementObject d in found)
                using (d)
                {
                    string serial = Convert.ToString(d["SerialNumber"]).Trim();
                    string model = Convert.ToString(d["Model"]).Trim();
                    if (result.Any(x => serial.Length > 0 && x.Serial == serial)) continue;
                    if (serial.Length == 0 && result.Any(x => x.Name.Equals(model, StringComparison.OrdinalIgnoreCase))) continue;
                    var c = new Component { Id = "disk:" + (serial.Length > 0 ? serial + ":" + model : Convert.ToString(d["DeviceID"])), Name = model, Serial = serial, Kind = "disk" };
                    SmartParser.Add(c, "smart_health", ProstoDesk.UiText.T("SMART недоступний для цього диска"), "", null, DateTime.UtcNow); result.Add(c);
                }
            }
            catch (Exception ex) { Storage.Log("Disk inventory: " + ex.Message); }
            var unique = ComponentDeduplicator.Merge(result);
            if (unique.Count != result.Count) Storage.Log("SMART: repeated device paths merged: " + result.Count + " -> " + unique.Count);
            return unique;
        }
        private static string Quote(string arg)
        {
            if (arg.IndexOf('"') >= 0 || arg.IndexOf('\r') >= 0 || arg.IndexOf('\n') >= 0) throw new ArgumentException("Некоректний аргумент smartctl");
            return "\"" + arg + "\"";
        }
        private static async Task<JObject> Run(string exe, string args, CancellationToken token)
        {
            using (var p = new Process { StartInfo = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } })
            {
                p.Start(); var output = BoundedText.ReadAsync(p.StandardOutput, 4 * 1024 * 1024); var error = BoundedText.ReadAsync(p.StandardError, 65536);
                var limit = DateTime.UtcNow.AddSeconds(20);
                try
                {
                    while (!p.HasExited)
                    {
                        token.ThrowIfCancellationRequested();
                        if (DateTime.UtcNow > limit) throw new TimeoutException(ProstoDesk.UiText.T("smartctl: перевищено час очікування"));
                        await Task.Delay(100, token).ConfigureAwait(false);
                    }
                    string json = await output.ConfigureAwait(false); string stderr = await error.ConfigureAwait(false);
                    if (json.Length > 4 * 1024 * 1024) throw new InvalidOperationException(ProstoDesk.UiText.T("Надто велика відповідь smartctl"));
                    // Non-zero SMART exit codes are bitmasks and can contain valid health data.
                    var obj = JObject.Parse(json);
                    int code = (int?)obj["smartctl"]?["exit_status"] ?? p.ExitCode;
                    if ((code & 3) != 0) throw new InvalidOperationException(ProstoDesk.UiText.T("smartctl: диск недоступний (код ") + code + ") " + stderr);
                    return obj;
                }
                finally
                {
                    if (!p.HasExited) { try { p.Kill(); p.WaitForExit(2000); } catch (Exception ex) { Storage.Log("smartctl cleanup: " + ex.Message); } }
                    if (!p.HasExited) { p.StandardOutput.Close(); p.StandardError.Close(); }
                    // Observe both pipe tasks even on timeout/cancellation/invalid JSON.
                    try { await Task.WhenAll(output, error).ConfigureAwait(false); } catch { }
                }
            }
        }
    }
}