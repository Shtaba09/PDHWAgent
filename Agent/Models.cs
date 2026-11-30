using System;
using System.Collections.Generic;
namespace HardwareAgent
{
    public enum HealthState { NoData = 0, OK = 1, Attention = 2, Fail = 3 }
    public sealed class Metric
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }
        public double? Value { get; set; }
        public DateTime ObservedUtc { get; set; }
        public HealthState State { get; set; }
        public string Reason { get; set; }
        public string UnavailableReason { get; set; }
    }
    public sealed class Component
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string Serial { get; set; }
        public DiskSmartReport Smart { get; set; }
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public FanInfo Fan { get; set; }
        public List<Metric> Metrics { get; set; } = new List<Metric>();
    }
    public sealed class DiskSmartReport
    {
        public double? HealthPercent { get; set; }
        public string HealthBasis { get; set; }
        public System.Collections.Generic.List<SmartAttribute> Attributes { get; set; } = new System.Collections.Generic.List<SmartAttribute>();
        public Newtonsoft.Json.Linq.JObject Raw { get; set; }
        public List<Newtonsoft.Json.Linq.JObject> AlternateRawReports { get; set; } = new List<Newtonsoft.Json.Linq.JObject>();
        public bool ShouldSerializeAlternateRawReports() => AlternateRawReports != null && AlternateRawReports.Count > 0;
    }
    public sealed class SmartAttribute
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int? Current { get; set; }
        public int? Worst { get; set; }
        public int? Threshold { get; set; }
        public string Raw { get; set; }
        public string WhenFailed { get; set; }
        public string Flags { get; set; }
    }
    public sealed class AgentSettings
    {
        public string ClientId { get; set; } = Guid.NewGuid().ToString("N");
        public string DisplayName { get; set; } = Environment.MachineName;
        public string ServerUrl { get; set; } = "";
        [Newtonsoft.Json.JsonConverter(typeof(ProtectedStringConverter))]
        public string EnrollmentToken { get; set; } = "";
        [Newtonsoft.Json.JsonConverter(typeof(ProtectedStringConverter))]
        public string ClientKey { get; set; } = "";
        public List<string> EnabledComponents { get; set; } = new List<string>();
        public bool SelectionConfigured { get; set; }
        public bool UseHwInfo { get; set; } = true;
        private bool useLhm, useHp, lhmSpecified, hpSpecified;
        public bool UseLibreHardwareMonitor { get { return useLhm; } set { useLhm = value; lhmSpecified = true; } }
        public bool UseHpWmi { get { return useHp; } set { useHp = value; hpSpecified = true; } }
        public bool UseSmartctl { get; set; } = true;
        [System.Runtime.Serialization.OnDeserialized]
        private void MigrateProviders(System.Runtime.Serialization.StreamingContext context)
        {
            // Once-only migration of legacy settings. Afterwards these are independent switches.
            if (!lhmSpecified) useLhm = !UseHwInfo;
            if (!hpSpecified) useHp = !UseHwInfo;
        }
        public bool StartHwInfoWithAgent { get; set; } = true;
        public string HwInfoExecutable { get; set; } = "";
        public List<FanRule> Fans { get; set; } = new List<FanRule>();
    }
    public sealed class FanRule
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool Enabled { get; set; }
        public bool CpuCooling { get; set; }
        public double CriticalAfterHours { get; set; } = 3;
    }
    public sealed class FanInfo
    {
        public bool CpuCooling { get; set; }
        public double CriticalAfterSeconds { get; set; } = 10800;
        public string ResetToken { get; set; } = "";
    }
    public sealed class Threshold
    {
        public double Warning { get; set; }
        public double Critical { get; set; }
        public int HoldSeconds { get; set; } = 60;
        public double Hysteresis { get; set; } = 2;
        public void Validate()
        {
            if (double.IsNaN(Warning) || double.IsInfinity(Warning) || double.IsNaN(Critical) || double.IsInfinity(Critical) || Warning >= Critical || HoldSeconds < 0 || HoldSeconds > 3600 || Hysteresis < 0 || Hysteresis > 20)
                throw new ArgumentException(ProstoDesk.UiText.T("Некоректні пороги сервера"));
        }
    }
    public sealed class ServerPolicy
    {
        public string Revision { get; set; } = "local-defaults-v1";
        // Keys: "component-id/metric-id", "cpu/temperature", "gpu/temperature", "disk/temperature".
        public Dictionary<string, Threshold> Thresholds { get; set; } = new Dictionary<string, Threshold>();
        public void Validate()
        {
            if (Thresholds == null || Thresholds.Count > 2000) throw new ArgumentException(ProstoDesk.UiText.T("Некоректна політика"));
            foreach (var t in Thresholds.Values) { if (t == null) throw new ArgumentException(ProstoDesk.UiText.T("Порожній поріг")); t.Validate(); }
        }
    }
    public sealed class Telemetry
    {
        public int SchemaVersion { get; set; } = 1;
        public string AgentVersion { get; set; } = System.Windows.Forms.Application.ProductVersion;
        public string EventId { get; set; } = Guid.NewGuid().ToString("N");
        public string ClientId { get; set; }
        public string DisplayName { get; set; }
        public string WindowsName { get; set; } = Environment.MachineName;
        public DateTime ObservedUtc { get; set; }
        public string PolicyRevision { get; set; }
        public int DroppedSamples { get; set; }
        public List<Component> Components { get; set; }
    }
    public sealed class ServerReply
    {
        public Newtonsoft.Json.Linq.JObject AgentUpdate { get; set; }
        public string AcceptedEventId { get; set; }
        public string ClientKey { get; set; }
        public ServerPolicy Policy { get; set; }
        public string ResetFanEventsToken { get; set; }
    }
}