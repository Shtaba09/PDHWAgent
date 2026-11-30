using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
namespace HardwareAgent
{
    internal sealed class SettingsForm : Form
    {
        private readonly TextBox name = new TextBox(), url = new TextBox(), token = new TextBox();
        private readonly CheckBox hwInfo = new CheckBox { Text = ProstoDesk.UiText.T("Читати HWiNFO Shared Memory"), AutoSize = true };
        private readonly CheckBox startHwInfo = new CheckBox { Text = ProstoDesk.UiText.T("Запускати HWiNFO з агентом (Sensors / трей)"), AutoSize = true };
        private readonly CheckBox lhm = new CheckBox { Text = ProstoDesk.UiText.T("LibreHardwareMonitor / PawnIO (CPU, GPU, плата)"), AutoSize = true };
        private readonly CheckBox hp = new CheckBox { Text = ProstoDesk.UiText.T("HP WMI (датчики BIOS на HP)"), AutoSize = true };
        private readonly CheckBox smartctl = new CheckBox { Text = ProstoDesk.UiText.T("smartctl (стан дисків і повний SMART)"), AutoSize = true };
        private readonly TextBox hwInfoPath = new TextBox();
        private readonly CheckedListBox components = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
        private readonly AgentSettings original;
        private readonly List<Component> available;
        public AgentSettings Result { get; private set; }
        public SettingsForm(AgentSettings original, IEnumerable<Component> catalog)
        {
            this.original = original; available = catalog.Where(c => c.Fan == null).GroupBy(c => c.Id).Select(g => g.First()).ToList();
            Text = ProstoDesk.UiText.T("Налаштування")+" • Hardware Agent "+System.Windows.Forms.Application.ProductVersion; Size = new Size(830, 800); MinimumSize = new Size(710, 700); StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 12 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 90)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            Add(layout, ProstoDesk.UiText.T("Зрозуміле ім’я ПК"), name, 0); Add(layout, ProstoDesk.UiText.T("Сервер контролю"), url, 1);
            Add(layout, ProstoDesk.UiText.T("Пароль реєстрації"), token, 2); token.UseSystemPasswordChar = true;
            var windows = new Label { Text = Environment.MachineName, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }; Add(layout, ProstoDesk.UiText.T("Ім’я Windows"), windows, 3);
            hwInfo.Checked = original.UseHwInfo; Add(layout, ProstoDesk.UiText.T("Джерело HWiNFO"), hwInfo, 4);
            startHwInfo.Checked = original.StartHwInfoWithAgent; Add(layout, ProstoDesk.UiText.T("Запуск HWiNFO"), startHwInfo, 5);
            hwInfoPath.Text = original.HwInfoExecutable;
            var pathRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            hwInfoPath.Dock = DockStyle.Fill; pathRow.Controls.Add(hwInfoPath, 0, 0);
            var browse = new Button { Text = ProstoDesk.UiText.T("Обрати…"), Dock = DockStyle.Fill }; browse.Click += (s, e) => {
                using (var picker = new OpenFileDialog { Title = ProstoDesk.UiText.T("Оберіть HWiNFO EXE"), Filter = "HWiNFO EXE|HWiNFO64.exe;HWiNFO32.exe;HWiNFOARM64.exe|EXE|*.exe", CheckFileExists = true })
                    if (picker.ShowDialog(this) == DialogResult.OK) hwInfoPath.Text = picker.FileName;
            }; pathRow.Controls.Add(browse, 1, 0); Add(layout, ProstoDesk.UiText.T("HWiNFO EXE\n(порожньо = авто)"), pathRow, 6);
            var autorun = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            var installTask = new Button { Text = ProstoDesk.UiText.T("Увімкнути (адмін)"), AutoSize = true };
            var removeTask = new Button { Text = ProstoDesk.UiText.T("Вимкнути"), AutoSize = true };
            installTask.Click += async (s, e) => { installTask.Enabled = removeTask.Enabled = false; try { MessageBox.Show(await HwInfoStartup.SetWindowsAutostart(false)); } catch (Exception ex) { MessageBox.Show(ex.Message); } finally { installTask.Enabled = removeTask.Enabled = true; } };
            removeTask.Click += async (s, e) => { installTask.Enabled = removeTask.Enabled = false; try { MessageBox.Show(await HwInfoStartup.SetWindowsAutostart(true)); } catch (Exception ex) { MessageBox.Show(ex.Message); } finally { installTask.Enabled = removeTask.Enabled = true; } };
            autorun.Controls.Add(installTask); autorun.Controls.Add(removeTask); Add(layout, ProstoDesk.UiText.T("Автозапуск Windows"), autorun, 7);
            var providers = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            lhm.Checked = original.UseLibreHardwareMonitor; hp.Checked = original.UseHpWmi; smartctl.Checked = original.UseSmartctl;
            providers.Controls.Add(lhm); providers.Controls.Add(hp); providers.Controls.Add(smartctl); Add(layout, ProstoDesk.UiText.T("Додаткові джерела"), providers, 8);
            var caption = new Label { Text = ProstoDesk.UiText.T("Компоненти / температури (вентилятори — окремою кнопкою)\nПісля зміни джерел збережіть і відкрийте налаштування знову."), Dock = DockStyle.Fill }; layout.Controls.Add(caption, 0, 9); layout.SetColumnSpan(caption, 2);
            layout.Controls.Add(components, 0, 10); layout.SetColumnSpan(components, 2);
            name.Text = original.DisplayName; url.Text = original.ServerUrl; token.Text = original.EnrollmentToken;
            foreach (var c in available) components.Items.Add(new Item(c), ComponentSelection.Enabled(c, original));
            foreach (string id in original.EnabledComponents.Where(id => !available.Any(c => c.Id == id)))
                components.Items.Add(new Item(new Component { Id = id, Name = id + ProstoDesk.UiText.T(" (зараз недоступний)"), Kind = "missing" }), true);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var save = new Button { Text = ProstoDesk.UiText.T("Зберегти"), AutoSize = true }; save.Click += Save;
            var cancel = new Button { Text = ProstoDesk.UiText.T("Скасувати"), DialogResult = DialogResult.Cancel, AutoSize = true };
            var test = new Button { Text = ProstoDesk.UiText.T("Перевірити з’єднання"), AutoSize = true }; test.Click += async (s, e) =>
            {
                test.Enabled = false;
                try
                {
                    using (var client = new ServerClient())
                    {
                        await client.TestConnection(url.Text, CancellationToken.None);
                        MessageBox.Show(ProstoDesk.UiText.T("Сервер відповідає. Для реєстрації натисніть «Зберегти». Пароль буде перевірено під час реєстрації."));
                    }
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, ProstoDesk.UiText.T("З’єднання"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { test.Enabled = true; }
            };
            buttons.Controls.Add(save); buttons.Controls.Add(cancel); buttons.Controls.Add(test); layout.Controls.Add(buttons, 0, 11); layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout); AcceptButton = save; CancelButton = cancel;
        }
        private static void Add(TableLayoutPanel layout, string title, Control control, int row)
        {
            layout.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row); control.Dock = DockStyle.Fill; layout.Controls.Add(control, 1, row);
        }
        private void Save(object sender, EventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException(ProstoDesk.UiText.T("Введіть зрозуміле ім’я ПК"));
                string endpoint = string.IsNullOrWhiteSpace(url.Text) ? "" : ServerClient.NormalizeUrl(url.Text);
                string executable = hwInfoPath.Text.Trim();
                if (executable.Length > 0) {
                    executable = HwInfoStartup.ResolveExecutable(executable, AppDomain.CurrentDomain.BaseDirectory);
                    if (startHwInfo.Checked && !System.IO.File.Exists(executable)) throw new ArgumentException(ProstoDesk.UiText.T("За вказаним шляхом немає HWiNFO EXE."));
                }
                Result = original; Result.DisplayName = name.Text.Trim(); Result.ServerUrl = endpoint; Result.EnrollmentToken = token.Text;
                Result.UseHwInfo = hwInfo.Checked;
                Result.UseLibreHardwareMonitor = lhm.Checked; Result.UseHpWmi = hp.Checked; Result.UseSmartctl = smartctl.Checked;
                Result.StartHwInfoWithAgent = startHwInfo.Checked; Result.HwInfoExecutable = executable;
                Result.SelectionConfigured = true; Result.EnabledComponents = components.CheckedItems.Cast<Item>().Select(x => x.Component.Id).ToList();
                DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }
        private sealed class Item
        {
            public Component Component { get; }
            public Item(Component component) { Component = component; }
            public override string ToString() => Component.Kind.ToUpperInvariant() + " • " + ComponentSummary.DisplayName(Component) + (string.IsNullOrEmpty(Component.Serial) ? "" : " • SN: " + Component.Serial);
        }
    }
}