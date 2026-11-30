using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
namespace HardwareAgent
{
    // Keep one large HWiNFO buffer; don't allocate a new LOH array every poll.
    public sealed class SnapshotBuffer
    {
        private byte[] bytes = new byte[0];
        public int Allocations { get; private set; }
        public int Capacity => bytes.Length;
        public byte[] Reserve(int length)
        {
            if (length < 44 || length > HwInfoSharedMemoryParser.MaximumBytes) throw new InvalidDataException(ProstoDesk.UiText.T("Некоректний розмір буфера HWiNFO"));
            if (bytes.Length < length) { bytes = new byte[length]; Allocations++; }
            return bytes;
        }
    }
    public static class EvaluationSnapshot
    {
        public static Component Copy(Component source)
        {
            // SMART reports are immutable after parsing/deduplication. Share the one cached
            // report; only mutable health-evaluation fields need a copy for each cycle.
            return new Component { Id = source.Id, Name = source.Name, Kind = source.Kind, Serial = source.Serial,
                Smart = source.Smart,
                Fan = source.Fan == null ? null : new FanInfo { CpuCooling = source.Fan.CpuCooling, CriticalAfterSeconds = source.Fan.CriticalAfterSeconds, ResetToken = source.Fan.ResetToken },
                Metrics = source.Metrics.Select(m => new Metric { Id=m.Id, Name=m.Name, Unit=m.Unit, Value=m.Value, ObservedUtc=m.ObservedUtc, State=m.State, Reason=m.Reason, UnavailableReason=m.UnavailableReason }).ToList() };
        }
    }
    internal static class MemoryDiagnostics
    {
        [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
        internal static void Write(string phase, string source, int count, int cache, int selected, int snapshotCapacity, int snapshotAllocations, int confirmedCount=0, int confirmedBytes=0, int monitoringGeneration=0)
        {
            using (var process = Process.GetCurrentProcess())
            {
                string gui = "";
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    gui = "; gdi=" + GetGuiResources(process.Handle, 0) + "; user=" + GetGuiResources(process.Handle, 1);
                Storage.Log("Memory: phase="+phase+"; source="+source+"; pid="+process.Id+"; privateMB="+(process.PrivateMemorySize64/1048576)+"; workingMB="+(process.WorkingSet64/1048576)+"; managedMB="+(GC.GetTotalMemory(false)/1048576)+"; gen0="+GC.CollectionCount(0)+"; gen1="+GC.CollectionCount(1)+"; gen2="+GC.CollectionCount(2)+"; handles="+process.HandleCount+"; threads="+process.Threads.Count+gui+"; catalog="+count+"; remembered="+cache+"; selected="+selected+"; hwBufferBytes="+snapshotCapacity+"; hwBufferAllocations="+snapshotAllocations+"; confirmedSnapshots="+confirmedCount+"; confirmedBytes="+confirmedBytes+"; monitoringGeneration="+monitoringGeneration);
            }
        }
    }
}