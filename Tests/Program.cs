using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using HardwareAgent;
internal static class Tests
{
    private static int count;
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
    private static int Main()
    {
        try
        {
            RestartTests.Run(Assert);
            DateTime now = DateTime.UtcNow;
            var counters = new Dictionary<string,double>(); var eval = new HealthEvaluator(counters); var policy = new ServerPolicy();
            var nvme = SmartParser.Parse(JObject.Parse("{\"model_name\":\"SSD\",\"serial_number\":\"S1\",\"smart_status\":{\"passed\":true},\"temperature\":{\"current\":43},\"nvme_smart_health_information_log\":{\"temperature\":316,\"critical_warning\":0,\"percentage_used\":12,\"media_errors\":0}}"), "/dev/nvme0", now);
            eval.Evaluate(nvme, policy, now);
            Assert(nvme.Metrics.Find(m=>m.Id=="temperature").Value==43, "NVMe global Celsius takes priority over raw Kelvin");
            var noData = SmartParser.Parse(JObject.Parse("{}"), "/dev/sda", now); eval.Evaluate(noData, policy, now);
            Assert(noData.Metrics.Find(m=>m.Id=="smart_health").State==HealthState.NoData, "missing SMART never becomes OK");
            var hot = new Component { Id="CPU", Kind="cpu", Metrics=new List<Metric> { new Metric { Id="temp", Unit="°C", Value=96, ObservedUtc=now } } };
            eval.Evaluate(hot, policy, now); Assert(hot.Metrics[0].State==HealthState.Attention,"transient critical temperature waits for hold interval");
            hot.Metrics[0].ObservedUtc=now.AddSeconds(61); eval.Evaluate(hot,policy,now.AddSeconds(61)); Assert(hot.Metrics[0].State==HealthState.Fail,"sustained CPU heat becomes FAIL");
            hot.Metrics[0].Value=94;eval.Evaluate(hot,policy,now.AddSeconds(62));Assert(hot.Metrics[0].State==HealthState.Fail,"hysteresis prevents flapping at 94 C");
            hot.Metrics[0].Value=70;eval.Evaluate(hot,policy,now.AddSeconds(63));Assert(hot.Metrics[0].State==HealthState.OK,"temperature recovers after cooling");
            var errors=nvme.Metrics.Find(m=>m.Id=="media_errors");errors.Value=3;errors.ObservedUtc=now.AddMinutes(5);eval.Evaluate(nvme,policy,now.AddMinutes(5));Assert(errors.State==HealthState.Fail,"new media errors compared to baseline trigger FAIL");
            eval.Evaluate(nvme,policy,now.AddMinutes(5).AddSeconds(5));Assert(errors.State==HealthState.Fail,"cached SMART retains the failure until telemetry can send");
            var other=SmartParser.Parse(JObject.Parse("{\"model_name\":\"SSD\",\"serial_number\":\"S2\",\"nvme_smart_health_information_log\":{\"media_errors\":3}}"),"/dev/nvme0",now.AddMinutes(5));eval.Evaluate(other,policy,now.AddMinutes(5));Assert(other.Metrics.Find(m=>m.Id=="media_errors").State==HealthState.Fail,"replacement disk with media errors is immediately critical");
            eval.Evaluate(nvme,policy,now.AddMinutes(17));Assert(errors.State==HealthState.NoData,"stale SMART becomes unavailable");
            policy.Thresholds["CPU/temp"]=new Threshold { Warning=50,Critical=60,HoldSeconds=0 };policy.Validate();hot.Metrics[0].ObservedUtc=now.AddMinutes(17);eval.Evaluate(hot,policy,now.AddMinutes(17));Assert(hot.Metrics[0].State==HealthState.Fail,"individual server policy overrides defaults");
            bool bad=false;try { new Threshold {Warning=90,Critical=80}.Validate(); } catch(ArgumentException){bad=true;}Assert(bad,"invalid server thresholds rejected");
            var ata=SmartParser.Parse(JObject.Parse("{\"ata_smart_attributes\":{\"table\":[{\"id\":197,\"raw\":{\"value\":2}}]}}"),"/dev/sdb",now);eval.Evaluate(ata,new ServerPolicy(),now);Assert(ata.Metrics.Find(m=>m.Id=="pending_sectors").State==HealthState.Fail,"ATA pending sectors trigger FAIL");
            var settings=new AgentSettings {EnrollmentToken="secret"};string json=Newtonsoft.Json.JsonConvert.SerializeObject(settings);Assert(!json.Contains("secret"),"settings encrypt enrollment token");Assert(Newtonsoft.Json.JsonConvert.DeserializeObject<AgentSettings>(json).EnrollmentToken=="secret","DPAPI settings round trip");
            Assert(nvme.Smart.HealthPercent==88,"NVMe remaining resource is 100 minus used percentage");
            var hdd=SmartParser.Parse(JObject.Parse("{\"smart_status\":{\"passed\":true},\"temperature\":{\"current\":35},\"ata_smart_attributes\":{\"table\":[{\"id\":231,\"name\":\"Vendor_Unknown\",\"value\":100,\"worst\":99,\"thresh\":10,\"raw\":{\"value\":2}}]}}"),"/dev/sdc",now);
            eval.Evaluate(hdd,new ServerPolicy(),now);
            Assert(!hdd.Smart.HealthPercent.HasValue,"HDD/unknown vendor attributes do not invent a health percentage");
            Assert(hdd.Smart.Attributes.Count==1 && hdd.Smart.Attributes[0].Worst==99 && hdd.Smart.Raw["ata_smart_attributes"]!=null,"full SMART attributes and raw report survive parsing");
            Assert(ComponentSummary.State(hdd)==HealthState.OK,"unsupported optional wear percentage does not mask valid SMART");
            var sata=SmartParser.Parse(JObject.Parse("{\"ata_smart_attributes\":{\"table\":[{\"id\":231,\"name\":\"SSD_Life_Left\",\"value\":97,\"raw\":{\"value\":2}}]}}"),"/dev/sdd",now);
            Assert(sata.Smart.HealthPercent==97,"recognized SATA SSD life uses normalized VALUE, not RAW");
            var standardized=SmartParser.Parse(JObject.Parse("{\"endurance_used\":{\"current_percent\":14},\"ata_smart_attributes\":{\"table\":[{\"id\":231,\"name\":\"SSD_Life_Left\",\"value\":50}]}}"),"/dev/sde",now);
            Assert(standardized.Smart.HealthPercent==86,"standardized endurance takes priority over vendor attribute fallback");
            Regression.Run(Assert);
            HpWmiTests.Run(Assert);
            HwInfoTests.Run(Assert);
            HwInfoStartupTests.Run(Assert);
            AgentDefaultsTests.Run(Assert);
            LocalStatusTests.Run(Assert);
            MemoryTests.Run(Assert);
            MonitoringLifetimeTests.Run(Assert);
            Console.WriteLine("SUCCESS: "+count+" checks");return 0;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}