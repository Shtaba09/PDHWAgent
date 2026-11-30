using System;
using System.Collections.Generic;
using HardwareAgent;
internal static class MonitoringLifetimeTests
{
    private sealed class Reader:IDisposable
    {
        internal static int Active;internal int Closed;
        internal Reader(){Active++;}public void Dispose(){Closed++;Active--;}
    }
    internal static void Run(Action<bool,string> check)
    {
        DateTime now=new DateTime(2026,10,17,0,0,0,DateTimeKind.Utc);Reader.Active=0;
        var cycle=new PeriodicResource<Reader>(()=>{if(Reader.Active!=0)throw new Exception("Readers overlap");return new Reader();},TimeSpan.FromMinutes(30));
        var first=cycle.Get(now);
        check(object.ReferenceEquals(first,cycle.Get(now.AddMinutes(29)))&&Reader.Active==1,"Monitoring reuses one reader during the configured cycle");
        var second=cycle.Get(now.AddMinutes(30));
        check(!object.ReferenceEquals(first,second)&&first.Closed==1&&Reader.Active==1&&cycle.Generation==2,"At30min previous reader closes BEFORE its replacement opens");
        for(int i=2;i<1000;i++)cycle.Get(now.AddMinutes(i*30));
        check(Reader.Active==1&&cycle.Generation==1000,"1000 scheduled renewals never accumulate concurrent reader instances");
        cycle.Dispose();cycle.Dispose();check(Reader.Active==0,"Monitoring shutdown disposes the final reader exactly once");
        bool denied=false;try{cycle.Get(now);}catch(ObjectDisposedException){denied=true;}check(denied,"Disposed monitoring cannot silently restart");
        int attempts=0;Reader prior=null;
        using(var retry=new PeriodicResource<Reader>(()=>{attempts++;if(attempts==2)throw new Exception("Open failed");return new Reader();},TimeSpan.FromMinutes(30)))
        {
            prior=retry.Get(now);try{retry.Get(now.AddMinutes(30));}catch(Exception){}
            check(prior.Closed==1&&Reader.Active==0,"Failed renewal releases old reader without keeping parallel providers");
            retry.Get(now.AddMinutes(30).AddSeconds(5));check(Reader.Active==1&&attempts==3,"Next polling cycle retries a failed monitoring open");
        }
        var history=new ConfirmedSnapshotHistory();
        check(!history.Record("bad",now,"{}","other")&&history.Count==0,"Unconfirmed or mismatched server reply never enters snapshot history");
        for(int i=0;i<20000;i++)history.Record(i.ToString(),now.AddSeconds(i),"{\"status\":\"OK\",\"sample\":"+i+"}",i.ToString());
        check(history.Count==2&&history.Latest.EventId=="19999"&&history.Previous.EventId=="19998","20,000 accepted samples retain exactly the latest two confirmed snapshots");
        var retained=history.Previous;
        history.Record("19999",now,"{}","19999");check(object.ReferenceEquals(history.Previous,retained),"Duplicate acknowledgement cannot evict the preceding snapshot");
        check(!history.Record("large",now,new string('x',120001),"large")&&history.Latest.EventId=="19999","Oversized retained report is rejected without replacing valid history");
        check(!history.Record("unicode",now,new string('я',70000),"unicode"),"Retained snapshot cap checks UTF8 bytes as well as characters");
        check(history.RetainedBytes<=240000,"Two confirmed reports have a strict240k UTF8 payload memory cap");
        history.Clear();check(history.Count==0&&history.Latest==null&&history.Previous==null,"Endpoint change/shutdown releases both confirmed snapshots");
    }
}