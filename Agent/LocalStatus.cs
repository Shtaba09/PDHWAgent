using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
namespace HardwareAgent
{
    public sealed class PcStatusSnapshot
    {
        public const int FreshnessSeconds = 60;
        public string DisplayName { get; private set; }
        public DateTime? UpdatedUtc { get; private set; }
        public string Status { get; private set; }
        public int Ok { get; private set; }
        public int Attention { get; private set; }
        public int Alert { get; private set; }
        public int NoData { get; private set; }
        public int Total => Ok + Attention + Alert + NoData;
        public static PcStatusSnapshot Create(string displayName, IEnumerable<Component> components, DateTime? updatedUtc)
        {
            var states = components.Select(ComponentSummary.State).ToList();
            return new PcStatusSnapshot { DisplayName = displayName, UpdatedUtc = updatedUtc,
                Ok = states.Count(s => s == HealthState.OK), Attention = states.Count(s => s == HealthState.Attention),
                Alert = states.Count(s => s == HealthState.Fail), NoData = states.Count(s => s == HealthState.NoData),
                Status = states.Any(s => s == HealthState.Fail) ? "ALERT" : states.Any(s => s == HealthState.Attention) ? "ATTENTION" : "OK" };
        }
        public string ToJson(DateTime now)
        {
            bool stale = !UpdatedUtc.HasValue || now - UpdatedUtc.Value > TimeSpan.FromSeconds(FreshnessSeconds) || UpdatedUtc.Value > now.AddSeconds(5);
            return JsonConvert.SerializeObject(new { schemaVersion = 1, agentVersion = System.Windows.Forms.Application.ProductVersion, windowsName = Environment.MachineName,
                displayName = DisplayName, status = stale ? "NO_DATA" : Status, lastKnownStatus = Status,
                updatedUtc = UpdatedUtc, generatedUtc = now, stale, staleAfterSeconds = FreshnessSeconds,
                counts = new { total = Total, ok = stale ? 0 : Ok, attention = stale ? 0 : Attention, alert = stale ? 0 : Alert, noData = stale ? Total : NoData } });
        }
    }
    public static class LocalStatus
    {
        public const string PipeName = "HardwareAgent.Status.v1";
        private static PcStatusSnapshot current = PcStatusSnapshot.Create(Environment.MachineName, new Component[0], null);
        public static void Publish(string name, IEnumerable<Component> components, DateTime updatedUtc)
        {
            // The immutable snapshot contains no reference to mutable telemetry or credentials.
            Interlocked.Exchange(ref current, PcStatusSnapshot.Create(name, components, updatedUtc));LocalDetails.Publish(components,updatedUtc);
        }
        public static string ReadDetailsJson()=>LocalDetails.ReadJson();
        public static string ReadJson() => Volatile.Read(ref current).ToJson(DateTime.UtcNow);
    }
    internal sealed class LocalStatusServer : IDisposable
    {
        private readonly string pipeName;private readonly Func<string> readSnapshot;
        internal LocalStatusServer(string pipeName=null,Func<string> read=null){this.pipeName=pipeName??LocalStatus.PipeName;readSnapshot=read??LocalStatus.ReadJson;}
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private Task worker;
        public void Start() { worker = Task.Run(() => Run(stop.Token)); }
        private static PipeSecurity Security()
        {
            var security = new PipeSecurity(); security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            using (var identity = WindowsIdentity.GetCurrent()) security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.Read | PipeAccessRights.Synchronize, AccessControlType.Allow));
            return security;
        }
        private async Task Run(CancellationToken token)
        {
            bool reported = false;
            PipeSecurity security;
            try { security = Security(); } catch (Exception ex) { Storage.Log("Local status security: " + ex.Message); return; }
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 8192, security))
                    using (token.Register(() => pipe.Dispose()))
                    {
                        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                        byte[] bytes = new UTF8Encoding(false).GetBytes(readSnapshot() + "\n");
                        Task write = pipe.WriteAsync(bytes, 0, bytes.Length, token);
                        if (await Task.WhenAny(write, Task.Delay(2000, token)).ConfigureAwait(false) != write) {
                            pipe.Dispose();
                            try { await write.ConfigureAwait(false); } catch (IOException) { } catch (ObjectDisposedException) { }
                        } else await write.ConfigureAwait(false);
                        // Keep the connection alive until the reader closes it (or a bounded timeout),
                        // so closing the server cannot discard a response buffered before the client reads.
                        Task<int> closed = pipe.ReadAsync(new byte[1], 0, 1, token);
                        if (await Task.WhenAny(closed, Task.Delay(2000, token)).ConfigureAwait(false) != closed) pipe.Dispose();
                        try { await closed.ConfigureAwait(false); } catch (IOException) { } catch (ObjectDisposedException) { }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ObjectDisposedException || ex is OperationCanceledException || ex is System.Security.SecurityException)
                {
                    if (token.IsCancellationRequested) break;
                    if (!reported) { Storage.Log("Local status interface: " + ex.GetType().Name + ": " + ex.Message); reported = true; }
                    try { await Task.Delay(1000, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                }
            }
        }
        public void Dispose()
        {
            stop.Cancel();
            if (worker == null || worker.Wait(3000)) stop.Dispose();
        }
    }
}