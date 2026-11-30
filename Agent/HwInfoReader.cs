using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Threading;

namespace HardwareAgent
{
    // Bounds-checked byte parser. No dependency on the bitness or packing of managed structs.
    public static class HwInfoSharedMemoryParser
    {
        public const int MaximumBytes = 32 * 1024 * 1024;
        private const uint ActiveSignature = 0x53695748;
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static uint U32(byte[] data, int offset) => BitConverter.ToUInt32(data, offset);
        private static string StringAt(byte[] data, int offset, int length, Encoding encoding)
        {
            int end = offset; while (end < offset + length && data[end] != 0) end++;
            return encoding.GetString(data, offset, end - offset).Trim();
        }
        private static long End(uint offset, uint stride, uint count) => (long)offset + (long)stride * count;
        public static int SnapshotLength(byte[] header, long capacity)
        {
            if (header == null || header.Length < 44) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: неповний заголовок Shared Memory"));
            if (!BitConverter.IsLittleEndian) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: непідтримуваний порядок байтів"));
            if (U32(header, 0) != ActiveSignature) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: Shared Memory неактивна; запустіть Sensors і перевірте Shared Memory Support"));
            uint version = U32(header, 4), revision = U32(header, 8);
            if (version != 1 && version != 2) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: непідтримувана версія Shared Memory ") + version);
            long headerSize = revision >= 1 ? 48 : 44;
            uint so = U32(header, 20), ss = U32(header, 24), sn = U32(header, 28), ro = U32(header, 32), rs = U32(header, 36), rn = U32(header, 40);
            int sensorMinimum = version == 2 ? 392 : 264, readingMinimum = version == 2 ? 460 : 316;
            if (header.Length < headerSize || so < headerSize || ro < headerSize || ss < sensorMinimum || rs < readingMinimum || ss > 65536 || rs > 65536 || sn > 10000 || rn > 100000)
                throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: некоректні розміри або кількість елементів"));
            long se = End(so, ss, sn), re = End(ro, rs, rn), length = Math.Max(headerSize, Math.Max(se, re));
            if (sn > 0 && rn > 0 && so < re && ro < se) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: секції Shared Memory перекриваються"));
            if (length > capacity || length > MaximumBytes) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: секції виходять за межі Shared Memory"));
            return (int)length;
        }
        private static string Name(byte[] data, int start, int legacyOffset, int utf8Offset, int legacyLength, uint version)
        {
            string user = version >= 2 ? StringAt(data, start + utf8Offset, legacyLength, Encoding.UTF8) : "";
            return user.Length > 0 ? user : StringAt(data, start + legacyOffset, legacyLength, Encoding.Default);
        }
        private static bool Headroom(string name)
        {
            return name.IndexOf("Distance to Tj", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Distance to Tjunction", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Thermal Headroom", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        private static string Category(string sensor, string label)
        {
            if (sensor.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) || label.Equals("CPU", StringComparison.OrdinalIgnoreCase)) return "cpu";
            if (sensor.StartsWith("GPU", StringComparison.OrdinalIgnoreCase) || label.StartsWith("GPU", StringComparison.OrdinalIgnoreCase)) return "gpu";
            return "board";
        }
        public static List<Component> Parse(byte[] data, DateTime now)
        {
            SnapshotLength(data, data == null ? 0 : data.Length);
            uint version = U32(data, 4), so = U32(data, 20), ss = U32(data, 24), sn = U32(data, 28), ro = U32(data, 32), rs = U32(data, 36), rn = U32(data, 40);
            DateTime observed;
            try { observed = Epoch.AddSeconds(BitConverter.ToInt64(data, 12)); }
            catch (ArgumentOutOfRangeException) { throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: некоректний час вимірювання")); }
            bool fresh = now - observed <= TimeSpan.FromSeconds(30) && observed <= now.AddSeconds(5);
            var result = new List<Component>();
            for (uint i = 0; i < rn; i++)
            {
                int r = (int)(ro + (long)i * rs); uint type = U32(data, r), index = U32(data, r + 4), reading = U32(data, r + 8);
                if (type != 1 && type != 3) continue; // Temperature or measured fan speed only.
                if (index >= sn) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: показник посилається на відсутній датчик"));
                int s = (int)(so + (long)index * ss);
                string sensorOriginal = StringAt(data, s + 8, 128, Encoding.ASCII);
                // smartctl remains the authoritative physical disk/SMART inventory.
                if (sensorOriginal.StartsWith("S.M.A.R.T", StringComparison.OrdinalIgnoreCase) || sensorOriginal.StartsWith("SMART", StringComparison.OrdinalIgnoreCase)) continue;
                string labelOriginal = StringAt(data, r + 12, 128, Encoding.ASCII);
                if (Headroom(labelOriginal)) continue;
                string sensor = Name(data, s, 136, 264, 128, version), label = Name(data, r, 140, 316, 128, version), unit = Name(data, r, 268, 444, 16, version);
                if (sensor.Length == 0) sensor = sensorOriginal;
                if (label.Length == 0) label = labelOriginal;
                if (Headroom(label)) continue;
                bool fan = type == 3, fahrenheit = !fan && (unit == "°F" || unit.Equals("F", StringComparison.OrdinalIgnoreCase));
                if (fan ? !unit.Equals("RPM", StringComparison.OrdinalIgnoreCase) : !fahrenheit && unit != "°C" && !unit.Equals("C", StringComparison.OrdinalIgnoreCase)) continue;
                double raw = BitConverter.ToDouble(data, r + 284); if (fahrenheit) raw = (raw - 32) * 5 / 9;
                string reason = !fresh ? ProstoDesk.UiText.T("Дані HWiNFO застарілі або час вимірювання некоректний") : double.IsNaN(raw) || double.IsInfinity(raw) || (fan ? raw < 0 : raw < -273.15 || raw > 1000) ? ProstoDesk.UiText.T("HWiNFO: недійсний показник") : null;
                string suffix = U32(data, s).ToString("x8") + ":" + U32(data, s + 4).ToString("x8") + ":" + reading.ToString("x8");
                string title = "HWiNFO • " + sensor + " • " + label;
                var c = new Component { Id = fan ? "fan:hwinfo:" + suffix : "hwinfo:temp:" + suffix, Name = title.Length > 256 ? title.Substring(0, 256) : title, Kind = fan ? "board" : Category(sensorOriginal, labelOriginal),
                    Fan = fan ? new FanInfo { CpuCooling = labelOriginal.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 || sensorOriginal.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) } : null };
                c.Metrics.Add(new Metric { Id = fan ? "fan_rpm" : "temperature", Name = label.Length == 0 ? (fan ? "Fan" : "Temperature") : label, Unit = fan ? "RPM" : "°C", Value = reason == null ? (double?)raw : null, ObservedUtc = observed, UnavailableReason = reason });
                if (result.Count >= 2048) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: забагато температур/RPM (ліміт 2048)"));
                result.Add(c);
            }
            return ComponentDeduplicator.Merge(result);
        }
    }

    public static class ComponentSelection
    {
        public static bool Enabled(Component component, AgentSettings settings)
        {
            return component.Fan == null && (component.Kind != "disk" || settings.UseSmartctl) && (settings.EnabledComponents.Contains(component.Id) || !settings.SelectionConfigured);
        }
    }

    internal sealed class HwInfoReader
    {
        private const string MapName = @"Global\HWiNFO_SENS_SM2", MutexName = @"Global\HWiNFO_SM2_MUTEX";
        private DateTime nextReport;
        private string lastReportStatus;
        private readonly byte[] header = new byte[48];
        private readonly SnapshotBuffer snapshotBuffer = new SnapshotBuffer();
        public int SnapshotCapacity => snapshotBuffer.Capacity;
        public int SnapshotAllocations => snapshotBuffer.Allocations;
        public string Diagnostic { get; private set; } = ProstoDesk.UiText.T("HWiNFO: очікування Shared Memory");
        public string StartupStatus { get; set; } = "";
        public bool SourcePresent { get; private set; }
        public static bool HasSharedMemory()
        {
            try { using (MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read)) return true; }
            catch (UnauthorizedAccessException) { return true; }
            catch (FileNotFoundException) { return false; }
        }
        public List<Component> Read(bool enabled)
        {
            var result = new List<Component>(); string details = ""; SourcePresent = false;
            try
            {
                if (!enabled) Diagnostic = ProstoDesk.UiText.T("HWiNFO: читання вимкнено в агенті");
                else
                {
                    byte[] snapshot;
                    using (var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read))
                    {
                    SourcePresent = true;
                    using (var mutex = Mutex.OpenExisting(MutexName, MutexRights.Synchronize | MutexRights.Modify))
                    {
                        bool locked = false;
                        try
                        {
                            try { locked = mutex.WaitOne(200); }
                            catch (AbandonedMutexException) { locked = true; throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: перерване оновлення Shared Memory; очікуємо наступний цикл")); }
                            if (!locked) throw new TimeoutException(ProstoDesk.UiText.T("HWiNFO: Shared Memory зайнята; повторимо читання"));
                            using (var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                            {
                                if (view.Capacity < 44) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: неповна Shared Memory"));
                                int headerBytes = (int)Math.Min(view.Capacity, header.Length);
                                if (view.ReadArray(0, header, 0, headerBytes) != headerBytes) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: неповний заголовок"));
                                int length = HwInfoSharedMemoryParser.SnapshotLength(header, view.Capacity);
                                snapshot = snapshotBuffer.Reserve(length);
                                if (view.ReadArray(0, snapshot, 0, length) != length) throw new InvalidDataException(ProstoDesk.UiText.T("HWiNFO: неповне читання Shared Memory"));
                            }
                        }
                        finally { if (locked) mutex.ReleaseMutex(); }
                    }
                    }
                    result = HwInfoSharedMemoryParser.Parse(snapshot, DateTime.UtcNow);
                    int valid = result.Count(c => c.Metrics.Any(m => m.Value.HasValue));
                    Diagnostic = "HWiNFO: " + valid + "/" + result.Count + ProstoDesk.UiText.T(" доступних датчиків температур/RPM");
                    if (DateTime.UtcNow >= nextReport || lastReportStatus != Diagnostic + "\n" + StartupStatus)
                    details = "Shared Memory format=" + BitConverter.ToUInt32(snapshot, 4) + "; sensor stride=" + BitConverter.ToUInt32(snapshot, 24) + "; reading stride=" + BitConverter.ToUInt32(snapshot, 36) + "\r\n" +
                        string.Join("\r\n", result.Select(c => c.Id + " | " + c.Name + " | " + c.Metrics[0].Value + " " + c.Metrics[0].Unit + " | " + c.Metrics[0].UnavailableReason));
                }
            }
            catch (FileNotFoundException) { Diagnostic = ProstoDesk.UiText.T("HWiNFO: Shared Memory не знайдено — запустіть Sensors та увімкніть Shared Memory Support"); }
            catch (WaitHandleCannotBeOpenedException) { Diagnostic = ProstoDesk.UiText.T("HWiNFO: mutex Shared Memory відсутній — перезапустіть Sensors"); }
            catch (UnauthorizedAccessException) { SourcePresent = true; Diagnostic = ProstoDesk.UiText.T("HWiNFO: доступ до Shared Memory заборонено; перевірте права запуску"); }
            catch (Exception ex) { Diagnostic = ex.Message.StartsWith("HWiNFO", StringComparison.Ordinal) ? ex.Message : "HWiNFO: " + ex.Message; }
            string reportStatus = Diagnostic + "\n" + StartupStatus;
            if (DateTime.UtcNow >= nextReport || lastReportStatus != reportStatus)
            {
                nextReport = DateTime.UtcNow.AddMinutes(1); lastReportStatus = reportStatus;
                try { Directory.CreateDirectory(Storage.Root); File.WriteAllText(Path.Combine(Storage.Root, "hwinfo-diagnostics.txt"), "Hardware Agent 1.6.2.2 • " + DateTime.UtcNow.ToString("o") + "\r\n" + StartupStatus + "\r\n" + Diagnostic + "\r\n" + details, new UTF8Encoding(false)); }
                catch (Exception ex) { Storage.Log("HWiNFO report: " + ex.Message); }
            }
            return result;
        }
    }
}