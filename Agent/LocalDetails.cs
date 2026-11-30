using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
namespace HardwareAgent
{
    internal sealed class HardwareDetailRow
    {public string component,kind,parameter,value,status,reason;}
    internal sealed class HardwareDetailSnapshot
    {public DateTime updatedUtc;public bool truncated;public HardwareDetailRow[] rows=new HardwareDetailRow[0];}
    internal static class LocalDetails
    {
        internal const string PipeName="HardwareAgent.Details.v1";
        private static HardwareDetailSnapshot snapshot=new HardwareDetailSnapshot();
        private static string Text(string value,int limit){value=(value??"").Replace('\r',' ').Replace('\n',' ');return value.Length<=limit?value:value.Substring(0,limit);}
        private static string State(HealthState state)=>state==HealthState.Fail?"ALERT":state==HealthState.Attention?"ATTENTION":state==HealthState.OK?"OK":"NO_DATA";
        internal static void Publish(IEnumerable<Component> components,DateTime updated)
        {
            var rows=new List<HardwareDetailRow>();bool truncated=false;
            foreach(var c in components.Take(128))
            {
                rows.Add(new HardwareDetailRow{component=ComponentSummary.DisplayName(c),kind=Text(c.Kind,20),parameter=ProstoDesk.UiText.T("Загальний стан"),value=State(ComponentSummary.State(c)),status=State(ComponentSummary.State(c)),reason=""});
                if(c.Smart?.HealthPercent!=null)rows.Add(new HardwareDetailRow{component=ComponentSummary.DisplayName(c),kind="disk",parameter=ProstoDesk.UiText.T("Залишковий ресурс"),value=c.Smart.HealthPercent.Value.ToString("0.#",CultureInfo.InvariantCulture)+" %",status=State(ComponentSummary.State(c)),reason=Text(c.Smart.HealthBasis,180)});
                foreach(var metric in c.Metrics.Take(64))
                {
                    if(rows.Count>=256){truncated=true;break;}
                    if((metric.Name??"").IndexOf("Distance to",StringComparison.OrdinalIgnoreCase)>=0)continue;
                    rows.Add(new HardwareDetailRow{component=ComponentSummary.DisplayName(c),kind=Text(c.Kind,20),parameter=Text(metric.Name,100),value=metric.Value.HasValue&& !double.IsNaN(metric.Value.Value)&&!double.IsInfinity(metric.Value.Value)?metric.Value.Value.ToString("0.##",CultureInfo.InvariantCulture)+" "+Text(metric.Unit,12):ProstoDesk.UiText.T("Немає даних"),status=State(metric.State),reason=Text(metric.Reason??metric.UnavailableReason,180)});
                }
                if(truncated||rows.Count>=256){truncated=true;break;}
            }
            Interlocked.Exchange(ref snapshot,new HardwareDetailSnapshot{updatedUtc=updated,rows=rows.Take(256).ToArray(),truncated=truncated});
        }
        internal static string ReadJson()
        {
            var current=Volatile.Read(ref snapshot);bool stale=current.updatedUtc==DateTime.MinValue||DateTime.UtcNow-current.updatedUtc>TimeSpan.FromSeconds(60)||current.updatedUtc>DateTime.UtcNow.AddSeconds(5);
            int count=current.rows.Length;while(true){string json=JsonConvert.SerializeObject(new{schemaVersion=1,agentVersion=System.Windows.Forms.Application.ProductVersion,updatedUtc=current.updatedUtc,stale,truncated=current.truncated||count<current.rows.Length,rows=current.rows.Take(count)});if(System.Text.Encoding.UTF8.GetByteCount(json)<=120000||count==0)return json;count/=2;}
        }
    }
}