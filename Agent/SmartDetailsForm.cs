using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace HardwareAgent
{
    internal sealed class SmartDetailsForm : Form
    {
        public SmartDetailsForm(Component disk)
        {
            Text = "SMART • " + disk.Name + " • Hardware Agent 1.6.2.2";
            Size = new Size(1150, 700); MinimumSize = new Size(750, 450); StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 10);
            var header = new Label { Dock = DockStyle.Top, Height = 90, Padding = new Padding(12), AutoEllipsis = true };
            double? health = ComponentSummary.HealthPercent(disk);
            header.Text = disk.Name + (string.IsNullOrEmpty(disk.Serial) ? "" : " • SN: " + disk.Serial) + "\r\n" +
                (health.HasValue ? ProstoDesk.UiText.T("Залишковий ресурс: ") + health.Value.ToString("0.#") + "%" : ProstoDesk.UiText.T("Відсоток ресурсу недоступний")) + "\r\n" +
                (disk.Smart?.HealthBasis ?? ProstoDesk.UiText.T("Дані SMART недоступні"));
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var attributes = new TabPage(ProstoDesk.UiText.T("Атрибути ATA SMART"));
            var table = Grid();
            foreach (string name in new[] { "ID", ProstoDesk.UiText.T("Параметр"), "VALUE", "WORST", "THRESH", "RAW", ProstoDesk.UiText.T("Коли відмовив"), "Flags" }) table.Columns.Add(name, name);
            if (disk.Smart != null) foreach (var a in disk.Smart.Attributes)
                table.Rows.Add(a.Id.ToString("X2") + " (" + a.Id + ")", a.Name, a.Current, a.Worst, a.Threshold, a.Raw, a.WhenFailed, a.Flags);
            if (table.Rows.Count == 0) table.Rows.Add("—", ProstoDesk.UiText.T("ATA-атрибутів немає; для NVMe дивіться вкладку «Всі параметри»"));
            attributes.Controls.Add(table); tabs.TabPages.Add(attributes);
            var all = new TabPage(ProstoDesk.UiText.T("Всі параметри")); var flat = Grid(); flat.Columns.Add("parameter", ProstoDesk.UiText.T("Параметр")); flat.Columns.Add("value", ProstoDesk.UiText.T("Значення"));
            if (disk.Smart?.Raw != null) Flatten(disk.Smart.Raw, "", flat); else flat.Rows.Add("SMART", ProstoDesk.UiText.T("Немає отриманих даних"));
            all.Controls.Add(flat); tabs.TabPages.Add(all);
            if (disk.Smart != null && disk.Smart.Attributes.Count == 0) tabs.SelectedTab = all;
            var raw = new TabPage(ProstoDesk.UiText.T("JSON звіт"));
            var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10), Text = disk.Smart?.Raw?.ToString(Formatting.Indented) ?? "{}" };
            raw.Controls.Add(text); tabs.TabPages.Add(raw);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6), FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { Text = ProstoDesk.UiText.T("Закрити"), AutoSize = true, DialogResult = DialogResult.OK };
            var export = new Button { Text = ProstoDesk.UiText.T("Зберегти SMART-звіт"), AutoSize = true, Enabled = disk.Smart?.Raw != null };
            export.Click += (s, e) =>
            {
                using (var dialog = new SaveFileDialog { Filter = "SMART JSON (*.json)|*.json", FileName = "smart-report.json" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        try { File.WriteAllText(dialog.FileName, text.Text, new UTF8Encoding(false)); }
                        catch (Exception ex) { MessageBox.Show(ex.Message, ProstoDesk.UiText.T("Збереження звіту")); }
            };
            footer.Controls.Add(close); footer.Controls.Add(export); Controls.Add(tabs); Controls.Add(header); Controls.Add(footer); AcceptButton = close; CancelButton = close;
        }
        private static DataGridView Grid() => new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White, ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText };
        private static void Flatten(JToken value, string path, DataGridView grid)
        {
            if (value is JObject)
                foreach (var p in ((JObject)value).Properties()) Flatten(p.Value, path.Length == 0 ? p.Name : path + "." + p.Name, grid);
            else if (value is JArray)
            { int index = 0; foreach (var item in (JArray)value) Flatten(item, path + "[" + index++ + "]", grid); }
            else grid.Rows.Add(path, value.Type == JTokenType.Null ? "—" : value.ToString());
        }
    }
}