using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using HardwareAgent;
internal static class LocalStatusTests
{
    private static Component C(HealthState state) => new Component { Id="id",Name="component",Kind="board",Metrics={new Metric{Id="temperature",Unit="°C",Value=40,State=state}} };
    internal static void Run(Action<bool,string> check)
    {
        var now=DateTime.UtcNow;
        check((string)JObject.Parse(PcStatusSnapshot.Create("PC",new Component[0],null).ToJson(now))["status"]=="NO_DATA","IPC startup is NO_DATA before first snapshot");
        check(PcStatusSnapshot.Create("PC",new[]{C(HealthState.OK)},now).Status=="OK","IPC healthy monitored PC is OK");
        check(PcStatusSnapshot.Create("PC",new[]{C(HealthState.OK),C(HealthState.Attention)},now).Status=="ATTENTION","IPC warning overrides OK");
        check(PcStatusSnapshot.Create("PC",new[]{C(HealthState.Fail),C(HealthState.Attention),C(HealthState.NoData)},now).Status=="ALERT","IPC critical overrides warning and missing data like tray");
        var snapshot=PcStatusSnapshot.Create("Тест ПК",new[]{C(HealthState.OK),C(HealthState.NoData)},now);
        check(snapshot.Status=="OK"&&snapshot.Total==2&&snapshot.NoData==1,"Missing sensors are diagnostic and do not mask available healthy readings");
        check(PcStatusSnapshot.Create("PC",new[]{C(HealthState.NoData)},now).Status=="OK","Missing optional sensors alone do not lower PC health");
        snapshot=PcStatusSnapshot.Create("Тест ПК",new[]{C(HealthState.OK)},now);
        var json=JObject.Parse(snapshot.ToJson(now.AddSeconds(60)));
        check((string)json["status"]=="OK"&&!(bool)json["stale"],"IPC snapshot is fresh through 60 seconds");
        json=JObject.Parse(snapshot.ToJson(now.AddSeconds(61)));
        check((string)json["status"]=="NO_DATA"&&(string)json["lastKnownStatus"]=="OK"&&(bool)json["stale"]&&(int)json["counts"]["noData"]==1,"IPC stale snapshot is NO_DATA and keeps last known state separately");
        check((string)JObject.Parse(snapshot.ToJson(now.AddSeconds(-10)))["status"]=="NO_DATA","IPC future-dated snapshot is not trusted");
        var component=C(HealthState.OK);snapshot=PcStatusSnapshot.Create("PC",new[]{component},now);component.Metrics[0].State=HealthState.Fail;
        check(snapshot.Status=="OK","IPC cache does not retain mutable metric references");
        json=JObject.Parse(snapshot.ToJson(now));
        check((int)json["schemaVersion"]==1&&json["windowsName"]!=null&&json["updatedUtc"]!=null&&json["generatedUtc"]!=null,"IPC version and freshness metadata available to external clients");
        check(!json.Properties().Any(p=>new[]{"password","clientKey","serverUrl","enrollmentToken","raw"}.Contains(p.Name)),"IPC exposes no credentials, endpoints or raw hardware reports");
        LocalStatus.Publish("Тест ПК",new[]{C(HealthState.Fail)},now);
        json=JObject.Parse(LocalStatus.ReadJson());
        check((string)json["displayName"]=="Тест ПК"&&(string)json["status"]=="ALERT","IPC atomic publication returns latest status and Ukrainian PC name");
        var detailed=C(HealthState.OK);LocalStatus.Publish("PC",new[]{detailed},now);var report=JObject.Parse(LocalStatus.ReadDetailsJson());
        check((int)report["schemaVersion"]==1&&((JArray)report["rows"]).Count>=2,"Detailed IPC exposes readable component rows separately from summary");
        detailed.Metrics[0].Value=999;check(!LocalStatus.ReadDetailsJson().Contains("999"),"Detailed IPC snapshot retains no mutable metric references");
        check(!LocalStatus.ReadDetailsJson().Contains("serverUrl")&&!LocalStatus.ReadDetailsJson().Contains("Raw"),"Detailed IPC never exposes credentials or raw SMART payload");
        var many=Enumerable.Range(0,500).Select(i=>C(HealthState.OK)).ToArray();LocalStatus.Publish("PC",many,now);report=JObject.Parse(LocalStatus.ReadDetailsJson());
        check(((JArray)report["rows"]).Count<=256&&System.Text.Encoding.UTF8.GetByteCount(LocalStatus.ReadDetailsJson())<=120000,"Detailed IPC remains row- and byte-bounded");
        check(JObject.Parse(LocalStatus.ReadJson())["rows"]==null,"Legacy summary pipe stays small and backwards compatible");
    }
}