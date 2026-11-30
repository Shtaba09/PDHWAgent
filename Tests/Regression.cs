using System;
using System.Collections.Generic;
using System.Linq;
using HardwareAgent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class Regression
{
    internal static void Run(Action<bool, string> check)
    {
        DateTime now = DateTime.UtcNow; var history = new MonitorHistory(); var policy = new ServerPolicy();
        var eval = new HealthEvaluator(new Dictionary<string,double>(), history);
        var c = new Component { Id="disk:A:model", Kind="disk", Metrics=new List<Metric> { new Metric { Id="crc_errors", Value=500, ObservedUtc=now } } }; var m=c.Metrics[0];
        eval.Evaluate(c,policy,now); check(m.State==HealthState.OK,"Historical CRC baseline remains OK");
        m.Value=501;m.ObservedUtc=now.AddMinutes(1);eval.Evaluate(c,policy,m.ObservedUtc);check(m.State==HealthState.Attention,"CRC increment is Attention, not Alert");
        history=JsonConvert.DeserializeObject<MonitorHistory>(JsonConvert.SerializeObject(history));eval=new HealthEvaluator(new Dictionary<string,double>(),history);
        m.ObservedUtc=now.AddDays(6);eval.Evaluate(c,policy,m.ObservedUtc);check(m.State==HealthState.Attention,"CRC weekly warning survives restart");
        m.ObservedUtc=now.AddDays(8);eval.Evaluate(c,policy,m.ObservedUtc);check(m.State==HealthState.OK,"CRC recovers after 7 days without increments");
        m.Value=0;m.ObservedUtc=now.AddDays(8).AddMinutes(1);eval.Evaluate(c,policy,m.ObservedUtc);check(m.State==HealthState.OK,"CRC reset is a new baseline without critical alert");
        m.Id="wear_used_percent";m.Unit="%";
        foreach(var item in new[] {Tuple.Create(60.0,HealthState.OK),Tuple.Create(59.9,HealthState.Attention),Tuple.Create(20.0,HealthState.Attention),Tuple.Create(19.9,HealthState.Fail)}) {m.Value=100-item.Item1;m.ObservedUtc=now;eval.Evaluate(c,policy,now);check(m.State==item.Item2,"SSD exact health boundary "+item.Item1);}
        foreach(string id in new[]{"media_errors","reported_uncorrectable","program_failures","erase_failures","end_to_end_errors","attribute_failure"}) {m.Id=id;m.Unit="";m.Value=1;eval.Evaluate(c,policy,now);check(m.State==HealthState.Fail,"Immediate critical SMART "+id);}
        var parsed=SmartParser.Parse(JObject.Parse("{\"ata_smart_attributes\":{\"table\":[{\"id\":171,\"name\":\"Program_Fail_Count\",\"raw\":{\"value\":1}},{\"id\":172,\"name\":\"Erase_Fail_Count\",\"raw\":{\"value\":1}},{\"id\":187,\"name\":\"Reported_Uncorrect\",\"raw\":{\"value\":1}}]}}"),"/dev/a",now);
        check(new[]{"program_failures","erase_failures","reported_uncorrectable"}.All(id=>parsed.Metrics.Any(x=>x.Id==id)),"Vendor-named critical ATA attributes parsed");
        var first=SmartParser.Parse(JObject.Parse("{\"model_name\":\"SSD\",\"serial_number\":\"A\",\"device\":{\"name\":\"/dev/sda\"}}"),"/dev/sda",now);
        var second=SmartParser.Parse(JObject.Parse("{\"model_name\":\"SSD\",\"serial_number\":\"A\",\"device\":{\"name\":\"/dev/csmi0,3\"}}"),"/dev/csmi0,3",now.AddSeconds(1));
        var different=SmartParser.Parse(JObject.Parse("{\"model_name\":\"SSD\",\"serial_number\":\"B\"}"),"/dev/sdb",now);
        var unique=ComponentDeduplicator.Merge(new[]{first,second,different});
        check(unique.Count==2,"One physical SSD via ATA and CSMI is merged, different serial preserved");
        check(unique[0].Smart.AlternateRawReports.Count==1,"Alternate raw SMART report preserved");
        check(!JsonConvert.SerializeObject(different).Contains("AlternateRawReports") && !JsonConvert.SerializeObject(different).Contains("\"Fan\""),"Old queued DTO shape remains stable for idempotent retries");
        history=new MonitorHistory();eval=new HealthEvaluator(new Dictionary<string,double>(),history);
        var fan=new Component {Id="fan:cpu0",Kind="board",Fan=new FanInfo {CpuCooling=true,CriticalAfterSeconds=10800}, Metrics=new List<Metric>{new Metric{Id="fan_rpm",Unit="RPM",Value=0,ObservedUtc=now}}};m=fan.Metrics[0];
        eval.Evaluate(fan,policy,now);check(m.State==HealthState.Attention,"Selected fan zero RPM immediately warns");
        for(int i=1;i<=360;i++){m.ObservedUtc=now.AddSeconds(i*30);eval.Evaluate(fan,policy,m.ObservedUtc);}
        check(m.State==HealthState.Fail,"CPU fan 3 hours of observed zero RPM alerts");
        m.Value=1000;m.ObservedUtc=m.ObservedUtc.AddSeconds(5);eval.Evaluate(fan,policy,m.ObservedUtc);check(m.State==HealthState.Fail,"Fan event remains latched after recovery");
        history.ResetFans();eval.Evaluate(fan,policy,m.ObservedUtc);check(m.State==HealthState.OK,"Manual fan event reset clears recovered fault");
        m.Value=null;m.ObservedUtc=m.ObservedUtc.AddSeconds(5);eval.Evaluate(fan,policy,m.ObservedUtc);check(m.State==HealthState.NoData,"Missing RPM is not zero RPM");
        m.Value=0;m.ObservedUtc=m.ObservedUtc.AddSeconds(5);eval.Evaluate(fan,policy,m.ObservedUtc);m.ObservedUtc=m.ObservedUtc.AddHours(5);eval.Evaluate(fan,policy,m.ObservedUtc);check(m.State==HealthState.Attention,"Unobserved offline hours cannot trigger CPU fan Alert");
        history=JsonConvert.DeserializeObject<MonitorHistory>(JsonConvert.SerializeObject(history));check(history.Fans.Values.Any(f=>f.Latched==HealthState.Attention),"Fan latch is persisted across restart");
        string error=ServerClient.DescribeFailure(422,"/api/v1/agents/register","{\"detail\":[{\"loc\":[\"body\",\"registrationPassword\"],\"type\":\"string_too_long\",\"input\":\"PRIVATE\",\"ctx\":{\"secret\":\"PRIVATE\"}}]}");
        check(error.Contains("registrationPassword") && !error.Contains("PRIVATE"),"Validation diagnostic exposes location/type, never secret input");
        string broken = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(broken,"{}");
            bool refused=false;
            try { typeof(Telemetry).Assembly.GetType("HardwareAgent.Outbox").GetMethod("Read").Invoke(null,new object[]{broken}); }
            catch(System.Reflection.TargetInvocationException ex) { refused=ex.InnerException is System.IO.InvalidDataException; }
            check(refused,"Missing queued EventId cannot silently generate a new event");
            check(System.IO.File.ReadAllText(broken)=="{}","Invalid queued file remains untouched");
        }
        finally { System.IO.File.Delete(broken); }
    }
}