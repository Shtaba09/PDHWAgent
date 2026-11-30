using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using HardwareAgent;
using Newtonsoft.Json.Linq;
internal static class MemoryTests
{
    internal static void Run(Action<bool,string> check)
    {
        var buffer = new SnapshotBuffer(); var firstBuffer = buffer.Reserve(8 * 1024 * 1024);
        bool reused = true;
        for (int i=0;i<20000;i++) reused &= object.ReferenceEquals(firstBuffer,buffer.Reserve(8 * 1024 * 1024));
        check(reused && buffer.Allocations==1,"20,000 HWiNFO polls reuse one 8MiB buffer instead of allocating it each time");
        var fixture = HwInfoTests.Fixture(DateTime.UtcNow); Buffer.BlockCopy(fixture,0,firstBuffer,0,fixture.Length);
        check(HwInfoSharedMemoryParser.Parse(firstBuffer,DateTime.UtcNow).Count==5,"Parser ignores unused capacity when a reused HWiNFO buffer is larger than current layout");
        check(object.ReferenceEquals(firstBuffer,buffer.Reserve(1024)),"Smaller HWiNFO layouts reuse the existing buffer");
        bool oversized=false;try{buffer.Reserve(HwInfoSharedMemoryParser.MaximumBytes+1);}catch(InvalidDataException){oversized=true;}
        check(oversized,"Reusable HWiNFO buffer cannot exceed the existing safety cap");
        var sharedRaw = JObject.Parse("{\"report\":\"" + new string('x',2*1024*1024) + "\"}");
        var disk = new Component {Id="disk:test",Kind="disk",Smart=new DiskSmartReport {Raw=sharedRaw},Metrics=new List<Metric>{new Metric {Id="temperature",Value=35}}};
        var copy=EvaluationSnapshot.Copy(disk);copy.Metrics[0].Value=95;copy.Metrics[0].Reason="test";
        check(object.ReferenceEquals(copy.Smart,disk.Smart)&&object.ReferenceEquals(copy.Smart.Raw,sharedRaw),"Per-poll evaluation shares cached 2MiB SMART instead of JSON round-trip cloning");
        check(disk.Metrics[0].Value==35&&disk.Metrics[0].Reason==null&&!object.ReferenceEquals(copy.Metrics[0],disk.Metrics[0]),"Evaluating a new snapshot cannot change cached SMART metrics");
        var fresh=new AgentSettings();check(fresh.UseHwInfo&&fresh.UseSmartctl&&!fresh.UseLibreHardwareMonitor&&!fresh.UseHpWmi,"Fresh settings enable HWiNFO/SMART and leave optional native sources disabled");
        var manual=Newtonsoft.Json.JsonConvert.DeserializeObject<AgentSettings>("{\"UseHwInfo\":true,\"UseLibreHardwareMonitor\":true,\"UseHpWmi\":true,\"UseSmartctl\":false}");
        check(manual.UseHwInfo&&manual.UseLibreHardwareMonitor&&manual.UseHpWmi&&!manual.UseSmartctl,"Presence of HWiNFO never overrides explicit independent provider switches");
        manual.UseHwInfo=false;check(manual.UseLibreHardwareMonitor&&manual.UseHpWmi,"Disabling HWiNFO does not change other explicitly configured providers");
        var legacy=Newtonsoft.Json.JsonConvert.DeserializeObject<AgentSettings>("{\"UseHwInfo\":false}");
        check(legacy.UseLibreHardwareMonitor&&legacy.UseHpWmi,"Legacy native-only settings migrate once without losing their active source");
        legacy.UseHwInfo=true;check(legacy.UseLibreHardwareMonitor&&legacy.UseHpWmi,"Migrated provider switches remain independent after HWiNFO is enabled");
        check(!ComponentSelection.Enabled(disk,new AgentSettings{UseSmartctl=false}),"Disabling SMART polling removes disks from active evaluation");
        var pending = new LatestSnapshot<List<Component>>(); List<Component> last = null;
        for (int i=0;i<20000;i++) { last=new List<Component>{new Component { Id="cpu",Name=i.ToString() }};pending.Publish(last); }
        check(object.ReferenceEquals(last,pending.Take()), "20,000 blocked-UI updates retain only the newest snapshot");
        check(pending.Take()==null,"Taking UI snapshot releases pending reference");
        DateTime now=DateTime.UtcNow;var cache=new ComponentCatalogCache(16);
        for(int i=0;i<500;i++) { var current=new List<Component>{new Component{Id="disk:"+i,Kind="disk",Smart=new DiskSmartReport{Raw=JObject.Parse("{\"large\":\"report\"}")}}}; cache.AddUnavailable(current,new string[0],now.AddSeconds(i)); }
        check(cache.Count==16,"Rotating hardware identities cannot grow remembered catalog beyond configured limit");
        var missing=new List<Component>();cache.AddUnavailable(missing,new string[0],now.AddSeconds(500));
        check(missing.Count==16 && missing.All(c=>c.Smart==null && c.Metrics.Count==1 && !c.Metrics[0].Value.HasValue),"Missing-device metadata retains no SMART reports or old measurements");
        missing.Clear();cache.AddUnavailable(missing,new string[0],now.AddHours(2));check(cache.Count==0&&missing.Count==0,"Unconfigured absent hardware expires");
        cache.AddUnavailable(new List<Component>{new Component{Id="chosen",Kind="cpu"}},new[]{"chosen"},now);
        missing.Clear();cache.AddUnavailable(missing,new[]{"chosen"},now.AddHours(2));check(missing.Count==1&&missing[0].Id=="chosen","Configured missing component remains visible as unavailable");
        var settings=new AgentSettings{SelectionConfigured=true};settings.EnabledComponents.Add("sensor:/intelcpu/0");
        var source=new List<Component>{new Component{Id="hwinfo:temp:1:0:1",Kind="cpu",Metrics=new List<Metric>{new Metric{Id="temperature",Name="CPU Package",Unit="°C",Value=35,ObservedUtc=now}}},new Component{Id="fan:hwinfo:1:0:2",Fan=new FanInfo()}};
        var projected=SensorSourceSelection.Project(source,settings);
        check(projected.Count==2&&projected.Any(c=>c.Id=="sensor:/intelcpu/0"&&c.Metrics[0].Value==35),"Legacy single-CPU selection uses HWiNFO without launching native provider");
        check(projected.Any(c=>c.Id==source[1].Id)&&source[0].Id.StartsWith("hwinfo:"),"Projection preserves source snapshot and never guesses fan identities");
        check(BoundedText.ReadAsync(new StringReader("1234"),4).GetAwaiter().GetResult()=="1234","Bounded subprocess output accepts exact limit");
        bool rejected=false;try{BoundedText.ReadAsync(new StringReader(new string('x',100000)),10).GetAwaiter().GetResult();}catch(InvalidDataException){rejected=true;}
        check(rejected,"Oversized subprocess output is drained and rejected without retaining all bytes");
        var manifest=new JObject{["version"]="1.5.6",["sha256"]=new string('a',64),["size"]=100,["downloadPath"]="/updates/package"};
        check(UpdateRelease.Parse(manifest).Version==new Version(1,5,6,0),"Update versions normalize for proper comparison");
        var url=AgentUpdates.Endpoint("http://192.168.0.192:8080","/updates/latest");
        check(url.AbsoluteUri=="http://192.168.0.192:8080/api/v1/agents/updates/latest","Agent update API uses configured hardware server and port");
        foreach(var name in new[]{"../escape","/absolute","C:/bad","sub/COM1.exe","sub//file","sub\\..\\escape"})
        {rejected=false;try{AgentUpdates.EntryPath(Path.GetTempPath(),name);}catch(IOException){rejected=true;}check(rejected,"Unsafe update archive path refused: "+name);}
        manifest["downloadPath"]="http://other.invalid/file";rejected=false;try{UpdateRelease.Parse(manifest);}catch(IOException){rejected=true;}check(rejected,"Update metadata cannot redirect to another server");
    }
}