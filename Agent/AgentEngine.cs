using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using Newtonsoft.Json;
namespace HardwareAgent
{
    internal sealed class AgentEngine
    {
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private AgentSettings settings;
        private readonly Dictionary<string, double> baselines;
        private readonly HealthEvaluator evaluator;
        private readonly MonitorHistory history;
        private static string HistoryPath => Path.Combine(Storage.Root, "monitor-history.json");
        private ServerPolicy policy = new ServerPolicy();
        private List<Component> disks = new List<Component>();
        private DateTime nextSmart, nextSend, nextRegister;
        private readonly PeriodicResource<MonitoringSession> monitoring = new PeriodicResource<MonitoringSession>(()=>new MonitoringSession(),TimeSpan.FromMinutes(30));
        private readonly ConfirmedSnapshotHistory confirmed = new ConfirmedSnapshotHistory();
        private int monitoringGeneration;
        private readonly HwInfoLauncher hwInfoLauncher = new HwInfoLauncher();
        private string lastHwInfoLaunchSettings;
        private readonly ServerClient server = new ServerClient();
        private readonly ComponentCatalogCache known = new ComponentCatalogCache();
        private DateTime nextMemoryReport;
        public List<Component> Catalog { get; private set; } = new List<Component>();
        public string LinkStatus { get; private set; } = ProstoDesk.UiText.T("Сервер не налаштовано");
        public string SensorStatus { get; private set; } = ProstoDesk.UiText.T("Виявлення компонентів…");
        public DateTime? LastSentUtc { get; private set; }
        public event Action<List<Component>> Updated;
        public AgentEngine(AgentSettings settings)
        {
            this.settings = settings;
            baselines = Storage.Read(Path.Combine(Storage.Root, "smart-baselines.json"), () => new Dictionary<string, double>());
            history = Storage.Read(HistoryPath, () => new MonitorHistory());
            history.Crc = history.Crc ?? new Dictionary<string, CrcHistory>(); history.Fans = history.Fans ?? new Dictionary<string, FanHistory>();
            settings.Fans = settings.Fans ?? new List<FanRule>();
            evaluator = new HealthEvaluator(baselines, history); ApplyEndpoint();
        }
        private void ApplyEndpoint()
        {
            nextSend = nextRegister = DateTime.MinValue;
            policy = string.IsNullOrWhiteSpace(settings.ServerUrl) ? new ServerPolicy() : Storage.Read(Path.Combine(Storage.EndpointDirectory(settings.ServerUrl), "policy.json"), () => new ServerPolicy());
            try { policy.Validate(); } catch { policy = new ServerPolicy(); }
        }
        public async Task SaveSettings(AgentSettings changed)
        {
            await gate.WaitAsync();
            try
            {
                int selectedCount = Catalog.Count(c => ComponentSelection.Enabled(c, changed)) + changed.Fans.Where(f => f.Enabled).Select(f => f.Id).Distinct().Count();
                if (selectedCount > 128) throw new ArgumentException(ProstoDesk.UiText.T("Сервер підтримує до 128 компонентів/датчиків на ПК. Зменште кількість вибраних температур або вентиляторів."));
                if (settings.UseSmartctl != changed.UseSmartctl) nextSmart = DateTime.MinValue;
                bool endpointChanged = settings.ServerUrl != changed.ServerUrl;
                if (endpointChanged || settings.EnrollmentToken != changed.EnrollmentToken) changed.ClientKey = "";
                Storage.Write(Storage.ConfigPath, changed); settings = changed;
                if (endpointChanged) { confirmed.Clear(); ApplyEndpoint(); } else nextRegister = DateTime.MinValue;
            }
            finally { gate.Release(); }
        }
        public async Task Run(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var readers=monitoring.Get(DateTime.UtcNow);
                        if(monitoringGeneration!=monitoring.Generation)
                        {
                            monitoringGeneration=monitoring.Generation;disks.Clear();nextSmart=DateTime.MinValue;
                            Storage.Log("Monitoring cycle: generation="+monitoringGeneration+"; intervalMinutes=30; confirmedSnapshots="+confirmed.Count);
                        }
                        var hwInfo=readers.HwInfo;var smart=readers.Smart;
                        var all = new List<Component>();
                        string launchSettings = JsonConvert.SerializeObject(new { settings.UseHwInfo, settings.StartHwInfoWithAgent, settings.HwInfoExecutable });
                        if (lastHwInfoLaunchSettings != launchSettings) { lastHwInfoLaunchSettings = launchSettings; hwInfoLauncher.StartIfRequested(settings); }
                        hwInfo.StartupStatus = hwInfoLauncher.Status;
                        var hwReadings = hwInfo.Read(settings.UseHwInfo);
                        all.AddRange(settings.UseLibreHardwareMonitor ? hwReadings : SensorSourceSelection.Project(hwReadings, settings));
                        if (settings.UseLibreHardwareMonitor || settings.UseHpWmi)
                        {
                            if (readers.Native == null) readers.Native = new HardwareReader();
                            try { all.AddRange(readers.Native.Read(settings.UseLibreHardwareMonitor, settings.UseHpWmi)); } catch (Exception ex) { Storage.Log(ProstoDesk.UiText.T("Датчики: ") + ex.Message); }
                        }
                        else if (readers.Native != null) readers.CloseNative();
                        if (!settings.UseSmartctl) disks.Clear();
                        else if (DateTime.UtcNow >= nextSmart)
                        {
                            disks = await smart.Read(token).ConfigureAwait(false);
                            nextSmart = DateTime.UtcNow.AddMinutes(5);
                        }
                        // Clone cached SMART metrics: per-cycle evaluation must not modify raw snapshots.
                        all.AddRange(disks.Select(EvaluationSnapshot.Copy));
                        all = ComponentDeduplicator.Merge(all);
                        known.AddUnavailable(all, settings.EnabledComponents.Concat(settings.Fans.Select(f => f.Id)), DateTime.UtcNow);
                        Catalog = all;
                        SensorStatus = (all.Count > 0 ? ProstoDesk.UiText.T("Компонентів: ") + all.Count + ". " : ProstoDesk.UiText.T("Датчики не знайдені. ")) + hwInfo.Diagnostic + " • " + (readers.Native == null ? ProstoDesk.UiText.T("LHM та HP WMI вимкнені") : readers.Native.Diagnostic) + " • " + (settings.UseSmartctl ? smart.Diagnostic : ProstoDesk.UiText.T("smartctl вимкнено"));
                        var selected = all.Where(c => ComponentSelection.Enabled(c, settings)).ToList();
                        foreach (var rule in settings.Fans.Where(f => f.Enabled))
                        {
                            var fan = all.FirstOrDefault(c => c.Id == rule.Id);
                            if (fan != null) fan = EvaluationSnapshot.Copy(fan);
                            if (fan == null) fan = new Component { Id = rule.Id, Kind = "board", Name = rule.Name ?? rule.Id, Fan = new FanInfo(), Metrics = new List<Metric> { new Metric { Id = "fan_rpm", Name = ProstoDesk.UiText.T("Оберти"), Unit = "RPM", Value = null, ObservedUtc = DateTime.UtcNow } } };
                            fan.Name = string.IsNullOrWhiteSpace(rule.Name) ? fan.Name : rule.Name;
                            fan.Fan = new FanInfo { CpuCooling = rule.CpuCooling, CriticalAfterSeconds = rule.CriticalAfterHours * 3600, ResetToken = history.FanResetToken };
                            selected.Add(fan);
                        }
                        // Keep enabled but currently missing hardware visible as unavailable.
                        foreach (var id in settings.EnabledComponents.Where(id => !all.Any(c => c.Id == id) && (settings.UseSmartctl || !id.StartsWith("disk:", StringComparison.Ordinal))))
                        {
                            var missing = new Component { Id = id, Name = id, Kind = "board" };
                            SmartParser.Add(missing, "unavailable", ProstoDesk.UiText.T("Компонент не знайдений"), "", null, DateTime.UtcNow); selected.Add(missing);
                        }
                        DateTime now = DateTime.UtcNow;
                        evaluator.RetainCurrentMetrics(selected);
                        foreach (var c in selected) evaluator.Evaluate(c, policy, now);
                        Storage.Write(Path.Combine(Storage.Root, "smart-baselines.json"), baselines);
                        Storage.Write(HistoryPath, history);
                        LocalStatus.Publish(settings.DisplayName, selected, now);
                        Updated?.Invoke(selected);
                        if (now >= nextMemoryReport)
                        {
                            nextMemoryReport = now.AddSeconds(30);
                            MemoryDiagnostics.Write("after-poll", "hwinfo="+settings.UseHwInfo+",lhm="+settings.UseLibreHardwareMonitor+",hp="+settings.UseHpWmi+",smart="+settings.UseSmartctl, Catalog.Count, known.Count, selected.Count, hwInfo.SnapshotCapacity, hwInfo.SnapshotAllocations, confirmed.Count, confirmed.RetainedBytes, monitoringGeneration);
                        }
                        if (!string.IsNullOrWhiteSpace(settings.ServerUrl) && now >= nextSend)
                        {
                            nextSend = now.AddSeconds(30);
                            var sample = new Telemetry { ClientId = settings.ClientId, DisplayName = settings.DisplayName, ObservedUtc = now, PolicyRevision = policy.Revision, Components = selected, DroppedSamples = 0 };
                            // Capture this sample's compact report before the asynchronous send.
                            // An unconfirmed attempt is discarded, never added to history/retry queue.
                            string statusSnapshot=LocalStatus.ReadDetailsJson();
                            try
                            {
                                if (now >= nextRegister)
                                {
                                    ApplyReply(await server.Register(settings, token).ConfigureAwait(false));
                                    nextRegister = now.AddHours(1);
                                }
                                var reply = await server.Send(settings, sample, token).ConfigureAwait(false);
                                if (reply.AcceptedEventId != sample.EventId) throw new InvalidOperationException(ProstoDesk.UiText.T("Сервер не підтвердив ID повідомлення"));
                                if(!confirmed.Record(sample.EventId,sample.ObservedUtc,statusSnapshot,reply.AcceptedEventId))throw new InvalidOperationException(ProstoDesk.UiText.T("Не вдалося зберегти підтверджений знімок"));
                                ApplyReply(reply); LastSentUtc = DateTime.UtcNow;
                                LinkStatus = ProstoDesk.UiText.T("Підключено • поточний стан надіслано");
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                            catch (Exception ex)
                            {
                                LinkStatus = (ex is ServerRequestException ? ProstoDesk.UiText.T("Сервер відхилив запит") : ProstoDesk.UiText.T("Помилка обміну із сервером")) + " • " + ex.Message;
                                // Invalid/revoked credentials must be rechecked at the next attempt.
                                nextRegister = DateTime.MinValue;
                                Storage.Log("Server: " + ex.Message);
                            }
                        }
                        if (string.IsNullOrWhiteSpace(settings.ServerUrl)) LinkStatus = ProstoDesk.UiText.T("Сервер не налаштовано • локальний моніторинг");
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) { SensorStatus = ProstoDesk.UiText.T("Помилка моніторингу: ") + ex.Message; Storage.Log(SensorStatus); LocalStatus.Publish(settings.DisplayName, new Component[0], DateTime.UtcNow); Updated?.Invoke(new List<Component>()); }
                    finally { gate.Release(); }
                    await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            finally { try { monitoring.Dispose(); } finally { server.Dispose(); confirmed.Clear(); } }
        }
        private void ApplyReply(ServerReply reply)
        {
            OfferedUpdate = null;
            if (reply.AgentUpdate != null)
                try { OfferedUpdate = UpdateRelease.Parse(reply.AgentUpdate); } catch (Exception ex) { Storage.Log("Update metadata: " + ex.Message); }
            if (!string.IsNullOrEmpty(reply.ResetFanEventsToken) && reply.ResetFanEventsToken != history.LastServerResetToken)
            {
                history.ResetFans(); history.LastServerResetToken = reply.ResetFanEventsToken; Storage.Write(HistoryPath, history);
            }
            if (reply.Policy != null)
            {
                Storage.Write(Path.Combine(Storage.EndpointDirectory(settings.ServerUrl), "policy.json"), reply.Policy);
                policy = reply.Policy;
            }
            if (!string.IsNullOrEmpty(reply.ClientKey))
            {
                settings.ClientKey = reply.ClientKey;
                Storage.Write(Storage.ConfigPath, settings);
            }
        }
        public void RefreshHardware() { nextSmart = DateTime.MinValue; }
        public async Task ResetFanEvents()
        {
            await gate.WaitAsync();
            try { history.ResetFans(); Storage.Write(HistoryPath, history); nextSend = DateTime.MinValue; }
            finally { gate.Release(); }
        }
        public volatile UpdateRelease OfferedUpdate;
        public string PolicyName => policy.Revision;
        public AgentSettings CopySettings() => JsonConvert.DeserializeObject<AgentSettings>(JsonConvert.SerializeObject(settings));
    }
}