using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HardwareAgent;
using Newtonsoft.Json;

internal static class HwInfoTests
{
    internal static void Put(byte[] data, int offset, uint value) { Buffer.BlockCopy(BitConverter.GetBytes(value),0,data,offset,4); }
    private static void Double(byte[] data, int offset, double value) { Buffer.BlockCopy(BitConverter.GetBytes(value),0,data,offset,8); }
    private static void Text(byte[] data, int offset, int length, string text, Encoding encoding)
    { Array.Clear(data,offset,length);byte[] bytes=encoding.GetBytes(text);Buffer.BlockCopy(bytes,0,data,offset,Math.Min(bytes.Length,length-1)); }
    internal static byte[] Fixture(DateTime now, uint version=2)
    {
        // Deliberately larger strides/padded offsets exercise descriptor-based addressing.
        uint sensorSize=version==2?420u:280u, readingSize=version==2?512u:336u;
        uint sensorOffset=64,readingOffset=sensorOffset+sensorSize*3+32;
        byte[] data=new byte[readingOffset+readingSize*7];
        Put(data,0,0x53695748);Put(data,4,version);Put(data,8,1);
        Buffer.BlockCopy(BitConverter.GetBytes((long)(now-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds),0,data,12,8);
        Put(data,20,sensorOffset);Put(data,24,sensorSize);Put(data,28,3);Put(data,32,readingOffset);Put(data,36,readingSize);Put(data,40,7);Put(data,44,2000);
        string[] sensors={"GIGABYTE B560M D3H (ITE IT8689E)","CPU [#0]: Intel Core","GPU [#0]: NVIDIA"};
        for(int i=0;i<3;i++)
        {
            int at=(int)(sensorOffset+i*sensorSize);Put(data,at,(uint)(0xf0000100+i));Put(data,at+4,0);
            Text(data,at+8,128,sensors[i],Encoding.ASCII);Text(data,at+136,128,sensors[i],Encoding.Default);
            if(version==2)Text(data,at+264,128,sensors[i],Encoding.UTF8);
        }
        string[] names={"CPU Fan","System 1","System 2","CPU Package","Core Distance to TjMAX","GPU Temperature","Fan PWM"};
        string[] local={"ЦП","Система 1","Система 2","Температура ЦП","Запас до TjMAX","Температура GPU","PWM"};
        for(int i=0;i<7;i++)
        {
            int at=(int)(readingOffset+i*readingSize);uint sensor=(uint)(i<3||i==6?0:i==5?2:1),type=(uint)(i<3||i==6?3:1);
            Put(data,at,type);Put(data,at+4,sensor);Put(data,at+8,(uint)(0x01000001+i));
            string unit=i==6?"%":i<3?"RPM":"°C";
            Text(data,at+12,128,names[i],Encoding.ASCII);Text(data,at+140,128,names[i],Encoding.Default);Text(data,at+268,16,unit,Encoding.Default);
            Double(data,at+284,new double[]{411,614,598,40,60,83.5,70}[i]);
            if(version==2){Text(data,at+316,128,local[i],Encoding.UTF8);Text(data,at+444,16,unit,Encoding.UTF8);}
        }
        return data;
    }
    private static bool Refused(byte[] data, DateTime now)
    { try { HwInfoSharedMemoryParser.Parse(data,now);return false; }catch(InvalidDataException){return true;} }
    internal static void Run(Action<bool,string> check)
    {
        DateTime now=DateTime.UtcNow;byte[] bytes=Fixture(now);var components=HwInfoSharedMemoryParser.Parse(bytes,now);
        check(components.Count==5,"HWiNFO V2 uses supplied section strides and finds three fans/two temperatures");
        check(components.Take(3).Select(c=>c.Metrics[0].Value).SequenceEqual(new double?[]{411,614,598}),"HWiNFO screenshot fan values are read from current Value, not min/max");
        check(components[0].Name.Contains("ЦП")&&components[1].Name.Contains("Система 1"),"HWiNFO UTF-8 Ukrainian sensor labels survive");
        check(components[0].Fan.CpuCooling&&!components[1].Fan.CpuCooling,"HWiNFO CPU fan hint uses original English label");
        check(components[3].Kind=="cpu"&&components[4].Kind=="gpu","HWiNFO temperature policy categories use original sensor groups");
        check(!components.Any(c=>c.Metrics[0].Value==60),"HWiNFO Distance to TjMAX cannot become a measured temperature");
        check(!components.Any(c=>c.Metrics[0].Value==70),"HWiNFO fan percent/PWM is not RPM");
        string firstId=components[0].Id;int r=(int)BitConverter.ToUInt32(bytes,32),rs=(int)BitConverter.ToUInt32(bytes,36),s=(int)BitConverter.ToUInt32(bytes,20);
        Text(bytes,r+316,128,"Інша назва",Encoding.UTF8);
        check(HwInfoSharedMemoryParser.Parse(bytes,now)[0].Id==firstId,"HWiNFO ID survives user rename and localization");
        Put(bytes,r+rs+8,BitConverter.ToUInt32(bytes,r+8));
        check(HwInfoSharedMemoryParser.Parse(bytes,now).Count==4,"Duplicate HWiNFO reading identity cannot cause duplicate component IDs");
        Put(bytes,r+rs+4,1);
        check(HwInfoSharedMemoryParser.Parse(bytes,now).Count==5,"HWiNFO reading ID is scoped to sensor identity, not globally");
        bytes=Fixture(now);Double(bytes,r+284,0);var zero=HwInfoSharedMemoryParser.Parse(bytes,now)[0];
        new HealthEvaluator(new Dictionary<string,double>()).Evaluate(zero,new ServerPolicy(),now);
        check(zero.Metrics[0].State==HealthState.Attention,"Fresh HWiNFO zero RPM triggers existing fan Attention rule");
        bytes=Fixture(now);Double(bytes,r+284,double.NaN);
        check(!HwInfoSharedMemoryParser.Parse(bytes,now)[0].Metrics[0].Value.HasValue,"HWiNFO NaN is unavailable and JSON-safe");
        bytes=Fixture(now);Double(bytes,r+284,-1);
        check(!HwInfoSharedMemoryParser.Parse(bytes,now)[0].Metrics[0].Value.HasValue,"HWiNFO negative RPM cannot mean a stopped fan");
        bytes=Fixture(now.AddMinutes(-2));var stale=HwInfoSharedMemoryParser.Parse(bytes,now);
        check(stale.All(c=>!c.Metrics[0].Value.HasValue),"Frozen HWiNFO timestamp makes every reading unavailable");
        var staleEval=new HealthEvaluator(new Dictionary<string,double>());foreach(var c in stale)staleEval.Evaluate(c,new ServerPolicy(),now);
        check(stale.All(c=>ComponentSummary.State(c)==HealthState.NoData),"Stale HWiNFO values cannot stay healthy or create new fan alerts");
        check(HwInfoSharedMemoryParser.Parse(Fixture(now.AddMinutes(1)),now).All(c=>!c.Metrics[0].Value.HasValue),"Future HWiNFO timestamps are not current data");
        bytes=Fixture(now);Put(bytes,0,0x44414544);check(Refused(bytes,now),"Inactive/DEAD HWiNFO map is rejected");
        bytes=Fixture(now);Put(bytes,4,3);check(Refused(bytes,now),"Unsupported HWiNFO future layout is rejected safely");
        check(Refused(new byte[20],now)&&Refused(null,now),"Truncated/null HWiNFO header is rejected safely");
        bytes=Fixture(now);Put(bytes,24,264);check(Refused(bytes,now),"HWiNFO V2 requires room for UTF-8 extension");
        bytes=Fixture(now);Put(bytes,32,(uint)s);check(Refused(bytes,now),"Overlapping HWiNFO sections are rejected");
        bytes=Fixture(now);Put(bytes,28,uint.MaxValue);check(Refused(bytes,now),"Malicious HWiNFO counts cannot overflow addressing or allocate unbounded memory");
        bytes=Fixture(now);Put(bytes,r+4,999);check(Refused(bytes,now),"HWiNFO dangling sensor index is rejected");
        bytes=Fixture(now);check(Refused(bytes.Take(bytes.Length-1).ToArray(),now),"HWiNFO section extending past snapshot is rejected");
        bytes=Fixture(now);Text(bytes,r+3*rs+444,16,"°F",Encoding.UTF8);Double(bytes,r+3*rs+284,212);
        check(HwInfoSharedMemoryParser.Parse(bytes,now)[3].Metrics[0].Value==100,"HWiNFO Fahrenheit temperatures convert to Celsius for existing policies");
        bytes=Fixture(now);Text(bytes,s+8,128,"S.M.A.R.T.: SSD",Encoding.ASCII);
        check(HwInfoSharedMemoryParser.Parse(bytes,now).Count==2,"HWiNFO disk/SMART groups do not duplicate smartctl inventory");
        check(HwInfoSharedMemoryParser.Parse(Fixture(now,1),now).Count==5,"Legacy HWiNFO V1 layout still works");
        bytes=Fixture(now,1);Put(bytes,8,0);check(HwInfoSharedMemoryParser.Parse(bytes,now).Count==5,"Legacy revision zero header works");
        var settings=new AgentSettings();var native=new Component{Id="sensor:cpu",Kind="cpu"};var temp=components[3];
        check(ComponentSelection.Enabled(native,settings)&&ComponentSelection.Enabled(temp,settings),"Current-source temperatures are monitored by default");
        settings.EnabledComponents.Add(temp.Id);check(ComponentSelection.Enabled(temp,settings),"Explicit HWiNFO temperature selection is honored");
        settings.SelectionConfigured=true;check(!ComponentSelection.Enabled(native,settings),"Configured component selection remains authoritative");
        check(JsonConvert.DeserializeObject<AgentSettings>("{}").UseHwInfo,"Old settings gain HWiNFO discovery without clearing identity or selections");
        settings.UseHwInfo=false;check(!JsonConvert.DeserializeObject<AgentSettings>(JsonConvert.SerializeObject(settings)).UseHwInfo,"User can persist disabling HWiNFO discovery");
    }
}