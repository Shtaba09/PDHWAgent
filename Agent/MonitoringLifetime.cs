using System;
using System.Text;
namespace HardwareAgent
{
    // The polling owner calls this synchronously under AgentEngine's gate.
    // Dispose the old source BEFORE opening another; never overlap provider instances.
    public sealed class PeriodicResource<T>:IDisposable where T:class,IDisposable
    {
        private readonly Func<T> create;private readonly TimeSpan interval;
        private T current;private DateTime next;private bool disposed;
        public int Generation {get;private set;}
        public PeriodicResource(Func<T> create,TimeSpan interval)
        {if(create==null)throw new ArgumentNullException(nameof(create));if(interval<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(interval));this.create=create;this.interval=interval;}
        public T Get(DateTime now)
        {
            if(disposed)throw new ObjectDisposedException(nameof(PeriodicResource<T>));
            if(current!=null&&now<next)return current;
            var old=current;current=null;old?.Dispose();
            current=create();if(current==null)throw new InvalidOperationException("Monitoring factory returned null");
            next=now.Add(interval);Generation++;return current;
        }
        public void Dispose(){if(disposed)return;disposed=true;var old=current;current=null;old?.Dispose();}
    }
    internal sealed class MonitoringSession:IDisposable
    {
        internal readonly HwInfoReader HwInfo=new HwInfoReader();
        internal readonly SmartReader Smart=new SmartReader();
        internal HardwareReader Native;
        internal void CloseNative(){var old=Native;Native=null;old?.Dispose();}
        public void Dispose(){CloseNative();} // HwInfo map/view/mutex are scoped to each Read.
    }
    public sealed class ConfirmedSnapshot
    {
        public string EventId{get;private set;}public DateTime ObservedUtc{get;private set;}public string ReportJson{get;private set;}public int Utf8Bytes{get;private set;}
        internal ConfirmedSnapshot(string id,DateTime time,string report){EventId=id;ObservedUtc=time;ReportJson=report;Utf8Bytes=Encoding.UTF8.GetByteCount(report);}
    }
    public sealed class ConfirmedSnapshotHistory
    {
        private readonly object gate=new object();private ConfirmedSnapshot previous,latest;
        public int Count{get{lock(gate)return latest==null?0:previous==null?1:2;}}
        public int RetainedBytes{get{lock(gate)return (latest?.Utf8Bytes??0)+(previous?.Utf8Bytes??0);}}
        public ConfirmedSnapshot Latest{get{lock(gate)return latest;}}
        public ConfirmedSnapshot Previous{get{lock(gate)return previous;}}
        // Keep compact immutable status only, never Telemetry/Component/RawSMART graphs.
        public bool Record(string eventId,DateTime observedUtc,string reportJson,string acceptedEventId)
        {
            if(string.IsNullOrEmpty(eventId)||eventId.Length>128||eventId!=acceptedEventId)return false;
            if(reportJson==null||reportJson.Length>120000||Encoding.UTF8.GetByteCount(reportJson)>120000)return false;
            lock(gate){if(latest!=null&&latest.EventId==eventId)return true;previous=latest;latest=new ConfirmedSnapshot(eventId,observedUtc,reportJson);return true;}
        }
        public void Clear(){lock(gate){previous=null;latest=null;}}
    }
}