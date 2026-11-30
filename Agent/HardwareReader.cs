using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using Microsoft.Win32;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
namespace HardwareAgent
{
    internal sealed class HardwareReader : IDisposable
    {
        // Include supported external cooling controllers and telemetry-capable PSUs.
        // Storage stays on smartctl; no duplicate LHM disk inventory.
        private Computer computer;
        private bool opened;
        private DateTime nextLhmOpen;
        private string lhmError;
        private readonly HpWmiReader hpWmi = new HpWmiReader();
        private DateTime nextReport;
        public string Diagnostic { get; private set; } = "";
        private static string PawnVersion()
        {
            try
            {
                return DriverInstallation.InstalledVersion();
            }
            catch (Exception ex) { Storage.Log("PawnIO detection: " + ex.Message); return null; }
        }
        public List<Component> Read(bool useLhm, bool useHpWmi)
        {
            if (!useLhm && computer != null) { Dispose(); }
            if (useLhm && computer == null) computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsMemoryEnabled = false, IsControllerEnabled = true, IsPsuEnabled = true, IsStorageEnabled = false };
            if (useLhm && !opened && DateTime.UtcNow >= nextLhmOpen)
            {
                nextLhmOpen = DateTime.UtcNow.AddMinutes(1);
                try { computer.Open(); opened = true; lhmError = null; }
                catch (Exception ex)
                {
                    lhmError = "LibreHardwareMonitor: " + ex.Message;
                    Storage.Log(lhmError);
                    try { computer.Close(); } catch { }
                }
            }
            var result = new List<Component>();
            if (opened)
            {
                try { foreach (var h in computer.Hardware) Walk(h, result); }
                catch (Exception ex) { lhmError = "LibreHardwareMonitor: " + ex.Message; Storage.Log(lhmError); }
            }
            // A failed LHM provider must not suppress independent HP WMI readings.
            if (useHpWmi) result.AddRange(hpWmi.Read(DateTime.UtcNow));
            string pawn = useLhm ? PawnVersion() : null;
            bool cpuMissing = !result.Any(c => c.Kind == "cpu" && c.Metrics.Any(m => m.Unit == "°C" && m.Value.HasValue));
            Diagnostic = !useLhm ? ProstoDesk.UiText.T("LHM/PawnIO вимкнено") : pawn == null ? ProstoDesk.UiText.T("PawnIO не виявлено: встановіть драйвер для температур CPU/плати") : "PawnIO " + pawn;
            if (cpuMissing && pawn != null) Diagnostic += ProstoDesk.UiText.T(" • Температура CPU недоступна; дивіться діагностику датчиків");
            Diagnostic += " • " + (useHpWmi ? hpWmi.Diagnostic : ProstoDesk.UiText.T("HP WMI вимкнено"));
            if (lhmError != null) Diagnostic += " • " + lhmError;
            if (cpuMissing) foreach (var cpu in result.Where(c => c.Kind == "cpu"))
                foreach (var m in cpu.Metrics.Where(m => m.Unit == "°C" && !m.Value.HasValue)) m.UnavailableReason = Diagnostic;
            if (DateTime.UtcNow >= nextReport)
            {
                nextReport = DateTime.UtcNow.AddMinutes(1);
                try
                {
                    var b = new StringBuilder();
                    b.AppendLine("Hardware Agent 1.6.2.2 • " + DateTime.UtcNow.ToString("o"));
                    b.AppendLine("Library: " + typeof(Computer).Assembly.FullName);
                    using (var identity = WindowsIdentity.GetCurrent()) b.AppendLine("Administrator: " + new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
                    b.AppendLine(Diagnostic);
                    foreach (var c in result) { b.AppendLine(c.Kind + " " + c.Name + " " + c.Id); foreach (var m in c.Metrics) b.AppendLine("  " + m.Name + " = " + (m.Value.HasValue ? m.Value.ToString() : "NULL") + " " + m.Unit + " " + m.Id); }
                    b.AppendLine("HP WMI sensor report"); b.AppendLine(hpWmi.Diagnostic); b.AppendLine(hpWmi.Report);
                    // Do not repeatedly execute the provider's deep hardware report in the polling loop.
                    Directory.CreateDirectory(Storage.Root);
                    File.WriteAllText(Path.Combine(Storage.Root, "sensor-diagnostics.txt"), b.ToString(), new UTF8Encoding(false));
                }
                catch (Exception ex) { Storage.Log("Sensor report: " + ex.Message); }
            }
            return result;
        }
        private static void Walk(IHardware h, List<Component> result)
        {
            var c = new Component { Id = "sensor:" + h.Identifier, Name = h.Name, Kind = Category(h.HardwareType.ToString()) };
            try
            {
                // The agent needs current readings, not LHM's per-sensor plotting history.
                foreach (var sensor in h.Sensors) { sensor.ValuesTimeWindow = TimeSpan.Zero; sensor.ClearValues(); }
                h.Update();
                foreach (var s in h.Sensors)
                {
                    s.ValuesTimeWindow = TimeSpan.Zero; s.ClearValues();
                    double? reading = s.Value.HasValue && !float.IsNaN(s.Value.Value) && !float.IsInfinity(s.Value.Value) ? (double?)s.Value.Value : null;
                    if (s.SensorType == SensorType.Fan)
                    {
                        result.Add(new Component { Id = "fan:" + s.Identifier, Name = h.Name + " • " + s.Name, Kind = "board", Fan = new FanInfo(),
                            Metrics = new List<Metric> { new Metric { Id = "fan_rpm", Name = s.Name, Unit = "RPM", Value = reading.HasValue && reading.Value >= 0 ? reading : null, ObservedUtc = DateTime.UtcNow } } });
                        continue;
                    }
                    // Distance to TjMax is thermal headroom, not a measured temperature.
                    if (s.SensorType == SensorType.Temperature && s.Name.IndexOf("Distance to TjMax", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string unit;
                    switch (s.SensorType) { case SensorType.Temperature: unit = "°C"; break; case SensorType.Load: if (c.Kind != "cpu" || !s.Name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase)) continue; unit = "%"; break; default: continue; }
                    c.Metrics.Add(new Metric { Id = s.Identifier.ToString(), Name = s.Name, Unit = unit, Value = reading, ObservedUtc = DateTime.UtcNow });
                }
                if (!c.Metrics.Any(x => x.Unit == "°C")) SmartParser.Add(c, "temperature", ProstoDesk.UiText.T("Температурний датчик недоступний"), "°C", null, DateTime.UtcNow);
            }
            catch (Exception ex) { SmartParser.Add(c, "temperature", ex.Message, "°C", null, DateTime.UtcNow); }
            result.Add(c);
            foreach (var sub in h.SubHardware) Walk(sub, result);
        }
        private static string Category(string type)
        {
            if (type == "Cpu") return "cpu";
            if (type.StartsWith("Gpu", StringComparison.Ordinal)) return "gpu";
            if (type == "Memory") return "memory";
            return "board";
        }
        public void Dispose() { try { if (computer != null) computer.Close(); } finally { opened = false; computer = null; lhmError = null; nextLhmOpen = DateTime.MinValue; } }
    }
}