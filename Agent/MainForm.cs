using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace HardwareAgent
{
    internal sealed class MainForm : Form
    {
        private readonly AgentEngine engine;
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly Dictionary<HealthState, Icon> icons = new Dictionary<HealthState, Icon>();
        private readonly DataGridView grid = new DataGridView();
        private readonly Label title = new Label(), status = new Label(), policy = new Label();
        private readonly System.Windows.Forms.Timer linkTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private Task worker;
        private readonly LatestSnapshot<List<Component>> pendingSnapshot = new LatestSnapshot<List<Component>>();
        private List<Component> latestSnapshot;
        private bool exiting, checkingUpdate, restarting;
        private readonly System.Diagnostics.Stopwatch uptime=System.Diagnostics.Stopwatch.StartNew();
        private readonly DailyRestartSchedule restartSchedule=new DailyRestartSchedule();
        private DateTime nextAutoUpdate;
        private HealthState? lastTrayState;
        public MainForm(AgentSettings settings, bool showAtStart)
        {
            Text = "Hardware Agent "+System.Windows.Forms.Application.ProductVersion; Size = new Size(1100, 680); MinimumSize = new Size(850, 440); StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10); BackColor = Color.FromArgb(243, 246, 250);
            using(var appIcon=Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using(var stateIcons=new ActivityIconSet(appIcon,mode=>null))
            foreach (var entry in new[] { Tuple.Create(HealthState.NoData, "unknown"), Tuple.Create(HealthState.OK, "online"), Tuple.Create(HealthState.Attention, "p2p"), Tuple.Create(HealthState.Fail, "offline") })
                icons[entry.Item1] = (Icon)stateIcons.Get(entry.Item2).Clone();
            Icon = icons[HealthState.NoData];
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), RowCount = 5, ColumnCount = 1 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            title.Text = settings.DisplayName + "  •  " + Environment.MachineName; title.Dock = DockStyle.Fill; title.Font = new Font(Font.FontFamily, 15, FontStyle.Bold); root.Controls.Add(title, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            var configure = new Button { Text = ProstoDesk.UiText.T("Налаштування"), AutoSize = true }; configure.Click += async (s, e) => await Configure();
            var refresh = new Button { Text = ProstoDesk.UiText.T("Оновити диски"), AutoSize = true }; refresh.Click += (s, e) => engine.RefreshHardware();
            var folder = new Button { Text = ProstoDesk.UiText.T("Відкрити журнал"), AutoSize = true }; folder.Click += (s, e) => { Directory.CreateDirectory(Storage.Root); System.Diagnostics.Process.Start("explorer.exe", Storage.Root); };
            var diagnostics = new Button { Text = ProstoDesk.UiText.T("Діагностика датчиків"), AutoSize = true };
            diagnostics.Click += (s, e) =>
            {
                string file = Path.Combine(Storage.Root, "sensor-diagnostics.txt");
                if (File.Exists(file)) System.Diagnostics.Process.Start("notepad.exe", file);
                else MessageBox.Show(ProstoDesk.UiText.T("Діагностичний звіт ще не створений. Зачекайте завершення першого читання датчиків."));
            };
            actions.Controls.Add(diagnostics);
            var hwInfoDiagnostics = new Button { Text = "HWiNFO", AutoSize = true };
            hwInfoDiagnostics.Click += (s, e) => {
                string file = Path.Combine(Storage.Root, "hwinfo-diagnostics.txt");
                if (File.Exists(file)) System.Diagnostics.Process.Start("notepad.exe", file);
                else MessageBox.Show(ProstoDesk.UiText.T("Зачекайте першого читання. HWiNFO має працювати в режимі Sensors з увімкненим Shared Memory Support."));
            };
            actions.Controls.Add(hwInfoDiagnostics);
            var update = new Button { Text = ProstoDesk.UiText.T("Перевірити оновлення"), AutoSize = true };
            update.Click += async (s, e) => await CheckUpdate(); actions.Controls.Add(update);
            var driver = new Button { Text = ProstoDesk.UiText.T("Драйвер датчиків"), AutoSize = true };
            driver.Click += async (s, e) => await DriverInstallation.InstallFromWindow(this);
            actions.Controls.Add(driver);
            var fans = new Button { Text = ProstoDesk.UiText.T("Вентилятори"), AutoSize = true }; fans.Click += async (s, e) => {
                try {
                    var changed = engine.CopySettings(); using (var dialog = new FanSettingsForm(changed, engine.Catalog)) {
                        if (dialog.ShowDialog(this) == DialogResult.OK) { changed.Fans = dialog.Result; await engine.SaveSettings(changed); }
                    }
                } catch (Exception ex) { MessageBox.Show(ProstoDesk.UiText.T("Не вдалося зберегти вентилятори: ") + ex.Message); }
            };
            var resetFans = new Button { Text = ProstoDesk.UiText.T("Скинути події вентиляторів"), AutoSize = true }; resetFans.Click += async (s, e) => {
                if (MessageBox.Show(ProstoDesk.UiText.T("Скинути зафіксовані події й час зупинки вентиляторів?\r\nЯкщо вентилятор досі стоїть, ATTENTION з’явиться знову."), ProstoDesk.UiText.T("Скидання подій"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) await engine.ResetFanEvents();
            };
            actions.Controls.Add(fans); actions.Controls.Add(resetFans);
            actions.Controls.Add(configure); actions.Controls.Add(refresh); actions.Controls.Add(folder); root.Controls.Add(actions, 0, 1);
            grid.Dock = DockStyle.Fill; grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false; grid.RowHeadersVisible = false; grid.AutoGenerateColumns = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.BackgroundColor = Color.White; grid.BorderStyle = BorderStyle.None; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; grid.RowTemplate.Height = 30;
            foreach (var c in new[] { Tuple.Create("component", ProstoDesk.UiText.T("Компонент"), 28f), Tuple.Create("metric", ProstoDesk.UiText.T("Температура (макс.)"), 18f), Tuple.Create("value", ProstoDesk.UiText.T("Стан диска / CPU"), 24f), Tuple.Create("bar", ProstoDesk.UiText.T("Індикатор"), 12f), Tuple.Create("state", ProstoDesk.UiText.T("Стан"), 14f), Tuple.Create("time", ProstoDesk.UiText.T("Виміряно"), 12f) })
                grid.Columns.Add(new DataGridViewTextBoxColumn { Name = c.Item1, HeaderText = c.Item2, FillWeight = c.Item3, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.CellPainting += PaintIndicator;
            grid.CellClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                var disk = grid.Rows[e.RowIndex].Tag as Component;
                if (disk != null && disk.Kind == "disk")
                    using (var details = new SmartDetailsForm(disk)) { details.Icon = Icon; details.ShowDialog(this); }
            }; root.Controls.Add(grid, 0, 2);
            status.Dock = DockStyle.Fill; status.AutoEllipsis = true; root.Controls.Add(status, 0, 3);
            policy.Dock = DockStyle.Fill; policy.ForeColor = Color.DimGray; root.Controls.Add(policy, 0, 4); Controls.Add(root);
            engine = new AgentEngine(settings); engine.Updated += UpdateSnapshot;
            var menu = new ContextMenuStrip(); menu.Items.Add(ProstoDesk.UiText.T("Відкрити"), null, (s, e) => OpenWindow()); menu.Items.Add(ProstoDesk.UiText.T("Налаштування"), null, async (s, e) => { OpenWindow(); await Configure(); });
            menu.Items.Add(ProstoDesk.UiText.T("Перевірити оновлення"), null, async (s, e) => { OpenWindow(); await CheckUpdate(); });
            menu.Items.Add(new ToolStripSeparator()); menu.Items.Add(ProstoDesk.UiText.T("Вийти"), null, async (s, e) => await ExitAgent());
            tray.ContextMenuStrip = menu; tray.Icon = icons[HealthState.NoData]; tray.Text = ProstoDesk.UiText.T("Моніторинг"); tray.Visible = true; tray.DoubleClick += (s, e) => OpenWindow();
            FormClosing += (s, e) => { if (!exiting) { e.Cancel = true; Hide(); } };
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) Hide(); };
            if (!showAtStart) { Opacity = 0; ShowInTaskbar = false; }
            linkTimer.Tick += (s, e) =>
            {
                if(restartSchedule.Due(uptime.Elapsed,exiting||restarting||checkingUpdate||!Enabled||OwnedForms.Length>0))
                { _ = RestartDaily(); return; }
                var offeredUpdate = engine.OfferedUpdate;
                if (!exiting && !checkingUpdate && (PDeskUpdates.Enabled || offeredUpdate != null && offeredUpdate.Version > AgentUpdates.CurrentVersion) && DateTime.UtcNow >= nextAutoUpdate)
                    _ = CheckUpdate(true);
                var incoming = pendingSnapshot.Take();
                if (incoming != null) { latestSnapshot = incoming; UpdateTray(incoming); if (Visible && WindowState != FormWindowState.Minimized) Render(incoming); }
                if (!Visible || WindowState == FormWindowState.Minimized) return;
                status.Text = engine.LinkStatus + (engine.LastSentUtc.HasValue ? ProstoDesk.UiText.T("\r\nНадіслано: ") + engine.LastSentUtc.Value.ToLocalTime().ToString("HH:mm:ss") : "") + " • " + engine.SensorStatus;
                policy.Text = ProstoDesk.UiText.T("Правила: ") + engine.PolicyName + ProstoDesk.UiText.T(" • Температури: 5 с • SMART: 5 хв • Надсилання: 30 с");
            };
            Shown += (s, e) =>
            {
                if (!showAtStart) Hide(); Opacity = 1;
                worker = Task.Run(() => engine.Run(stop.Token)); linkTimer.Start();
                if (!File.Exists(Path.Combine(Storage.Root, "welcome.seen")))
                {
                    tray.ShowBalloonTip(6000, "Hardware Agent", ProstoDesk.UiText.T("Агент працює у треї. Відкрийте «Налаштування», задайте ім’я, сервер і компоненти."), ToolTipIcon.Info);
                    File.WriteAllText(Path.Combine(Storage.Root, "welcome.seen"), "1");
                }
            };
        }
        private void OpenWindow() { ShowInTaskbar = true; Show(); WindowState = FormWindowState.Normal; if (latestSnapshot != null) Render(latestSnapshot); Activate(); }
        private async Task Configure()
        {
            using (var dialog = new SettingsForm(engine.CopySettings(), engine.Catalog))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { await engine.SaveSettings(dialog.Result); title.Text = dialog.Result.DisplayName + "  •  " + Environment.MachineName; engine.RefreshHardware(); }
                catch (Exception ex) { MessageBox.Show(ProstoDesk.UiText.T("Не вдалося зберегти: ") + ex.Message); }
            }
        }
        private void UpdateSnapshot(List<Component> snapshot)
        {
            if (!exiting) pendingSnapshot.Publish(snapshot);
        }

        private void Render(List<Component> snapshot)
        {
            if (exiting) return;
            int wanted = Math.Max(1, snapshot.Count);
            while (grid.Rows.Count > wanted) { var old = grid.Rows[grid.Rows.Count - 1]; grid.Rows.RemoveAt(grid.Rows.Count - 1); old.Tag = null; old.Dispose(); }
            while (grid.Rows.Count < wanted) grid.Rows.Add();
            if (snapshot.Count == 0)
            {
                var empty = grid.Rows[0]; empty.Tag = null;
                SetCells(empty, new object[] { ProstoDesk.UiText.T("Немає вибраних/доступних компонентів"), "—", ProstoDesk.UiText.T("Відкрийте налаштування"), "", ProstoDesk.UiText.T("Немає даних"), "" });
                foreach (DataGridViewCell cell in empty.Cells) cell.ToolTipText = "";
                return;
            }
            for (int index = 0; index < snapshot.Count; index++)
            {
                var c = snapshot[index];
                double? temperature = ComponentSummary.Temperature(c), health = ComponentSummary.HealthPercent(c), load = ComponentSummary.CpuLoad(c);
                var state = ComponentSummary.State(c);
                var smart = c.Metrics.FirstOrDefault(m => m.Id == "smart_health");
                string value = c.Fan != null ? (c.Metrics.FirstOrDefault(m => m.Unit == "RPM")?.Value?.ToString("0") ?? "—") + " RPM" + (c.Fan.CpuCooling ? " • CPU FAN" : "") : c.Kind == "disk"
                    ? (health.HasValue ? health.Value.ToString("0.#") + "% • " : "") +
                      (smart == null || smart.State == HealthState.NoData ? ProstoDesk.UiText.T("SMART недоступний") : smart.Value == 1 ? "SMART OK" : "SMART FAIL") + "  ›"
                    : load.HasValue ? "CPU: " + load.Value.ToString("0.#") + "%" : "—";
                var row = grid.Rows[index]; row.Tag = c;
                SetCells(row, new object[] { ComponentSummary.DisplayName(c), temperature.HasValue ? temperature.Value.ToString("0.#") + " °C" : "—", value, "", StateName(state),
                    c.Metrics.Count > 0 ? c.Metrics.Max(m => m.ObservedUtc).ToLocalTime().ToString("HH:mm:ss") : "—" });
                Color color = StateColor(state);
                if (row.Cells["state"].Style.ForeColor != color) row.Cells["state"].Style.ForeColor = color;
                string reason = string.Join("\r\n", ComponentSummary.Relevant(c).Where(m => m.State != HealthState.OK).Select(m => m.Name + ": " + m.Reason));
                string tooltip = c.Name + "\r\n" + c.Id + "\r\n" + reason +
                    (c.Kind == "disk" ? "\r\n" + c.Smart?.HealthBasis + ProstoDesk.UiText.T("\r\nНатисніть на диск: всі доступні параметри SMART") : "");
                foreach (DataGridViewCell cell in row.Cells) if (cell.ToolTipText != tooltip) cell.ToolTipText = tooltip;
            }
            grid.InvalidateColumn(grid.Columns["bar"].Index);
        }
        private static void SetCells(DataGridViewRow row, object[] values)
        {
            for (int i=0; i<values.Length; i++) if (!object.Equals(row.Cells[i].Value, values[i])) row.Cells[i].Value = values[i];
        }

        private void UpdateTray(List<Component> snapshot)
        {
            var states = snapshot.Select(ComponentSummary.State).ToList();
            HealthState worst = states.Any(x => x == HealthState.Fail) ? HealthState.Fail : states.Any(x => x == HealthState.Attention) ? HealthState.Attention : HealthState.OK;
            if (lastTrayState == worst) return;
            lastTrayState = worst;
            tray.Icon = icons[worst]; Icon = icons[worst]; tray.Text = "Hardware Agent • " + StateName(worst);
        }
        private void PaintIndicator(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != grid.Columns["bar"].Index) return;
            e.PaintBackground(e.ClipBounds, true);
            var c = grid.Rows[e.RowIndex].Tag as Component;
            var state = c == null ? HealthState.NoData : ComponentSummary.State(c);
            double? health = c == null ? null : ComponentSummary.HealthPercent(c);
            var area = new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y + 9, Math.Max(4, e.CellBounds.Width - 16), Math.Max(4, e.CellBounds.Height - 18));
            using (var background = new SolidBrush(Color.FromArgb(225, 232, 240))) e.Graphics.FillRectangle(background, area);
            var fill = area; fill.Width = Math.Max(1, (int)(area.Width * (health.HasValue ? health.Value / 100 : 1)));
            using (var brush = new SolidBrush(StateColor(state))) e.Graphics.FillRectangle(brush, fill);
            using (var pen = new Pen(StateColor(state))) e.Graphics.DrawRectangle(pen, area);
            e.Handled = true;
        }
        private static string StateName(HealthState state) => state == HealthState.OK ? "OK" : state == HealthState.Attention ? "ATTENTION" : state == HealthState.Fail ? "ALERT" : ProstoDesk.UiText.T("Немає даних");
        private static Color StateColor(HealthState state) => state == HealthState.OK ? Color.FromArgb(25, 160, 94) : state == HealthState.Attention ? Color.FromArgb(210, 145, 12) : state == HealthState.Fail ? Color.FromArgb(218, 53, 68) : Color.FromArgb(133, 146, 163);
        private async Task CheckUpdate(bool automatic = false)
        {
            if (checkingUpdate) return;
            checkingUpdate = true; nextAutoUpdate = DateTime.UtcNow.AddMinutes(5);
            try
            {
                var release = await AgentUpdates.Latest(engine.CopySettings());
                if (release.Version <= AgentUpdates.CurrentVersion) { if (!automatic) MessageBox.Show(this, ProstoDesk.UiText.T("Встановлена актуальна версія агента."), ProstoDesk.UiText.T("Оновлення")); return; }
                if (!automatic && MessageBox.Show(this, ProstoDesk.UiText.T("Доступна версія ") + release.Version + ProstoDesk.UiText.T(". Завантажити й установити?\r\nАгент перезапуститься; налаштування та HWiNFO збережуться."), ProstoDesk.UiText.T("Оновлення"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                string script = await AgentUpdates.Stage(engine.CopySettings(), release, null);
                AgentUpdates.RunInstaller(script);
                await ExitAgent(false);
            }
            catch (Exception ex) { Storage.Log("Update: " + AgentUpdates.Explain(ex)); if (!automatic) MessageBox.Show(this, AgentUpdates.Explain(ex), ProstoDesk.UiText.T("Оновлення не встановлено"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { checkingUpdate = false; }
        }
        private async Task RestartDaily()
        {
            if(restarting||exiting)return;restarting=true;
            try
            {
                DailyRestart.StartHelper();
                Storage.Log("Daily restart: graceful shutdown after 24h; existing client ID/credentials/history retained");
                await ExitAgent(false);
            }
            catch(Exception ex){Storage.Log("Daily restart failed: "+ex);restartSchedule.Failed(uptime.Elapsed);}
            finally{restarting=false;}
        }
        private async Task ExitAgent(bool confirm = true)
        {
            if (exiting) return;
            if (confirm && MessageBox.Show(ProstoDesk.UiText.T("Зупинити моніторинг цього ПК?"), ProstoDesk.UiText.T("Вихід"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            exiting = true; stop.Cancel(); linkTimer.Stop(); Hide(); tray.Visible = false;
            if (worker != null) await worker;
            tray.Dispose(); foreach (var icon in icons.Values) icon.Dispose(); stop.Dispose(); Close();
        }
    }
}