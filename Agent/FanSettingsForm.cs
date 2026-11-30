using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace HardwareAgent
{
    internal sealed class FanSettingsForm : Form
    {
        private readonly DataGridView grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        internal List<FanRule> Result { get; private set; }
        internal FanSettingsForm(AgentSettings settings, IEnumerable<Component> catalog)
        {
            Text = ProstoDesk.UiText.T("Вентилятори")+" • Hardware Agent "+System.Windows.Forms.Application.ProductVersion; Size = new Size(1000, 530); MinimumSize = new Size(780, 380); StartPosition = FormStartPosition.CenterParent;
            var info = new Label { Dock = DockStyle.Top, Height = 65, Text = ProstoDesk.UiText.T("Виберіть вентилятори, які повинні обертатися постійно.\r\n0 RPM → ATTENTION; для позначеного CPU FAN після заданого часу → ALERT. Події зберігаються до ручного скидання.\r\nВідсутній датчик не вважається зупинкою. Невідомі Fan #1/#2 можна назвати вручну.") };
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "enabled", HeaderText = ProstoDesk.UiText.T("Контроль"), FillWeight = 12 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "source", HeaderText = ProstoDesk.UiText.T("Датчик плати"), ReadOnly = true, FillWeight = 45 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "rpm", HeaderText = "RPM", ReadOnly = true, FillWeight = 12 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "available", HeaderText = ProstoDesk.UiText.T("Стан датчика"), ReadOnly = true, FillWeight = 30 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "alias", HeaderText = ProstoDesk.UiText.T("Назва"), FillWeight = 25 });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "cpu", HeaderText = "CPU FAN", FillWeight = 13 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "hours", HeaderText = ProstoDesk.UiText.T("Alert через, год"), FillWeight = 18 });
            var fans = catalog.Where(c => c.Fan != null).GroupBy(c => c.Id).Select(g => g.First()).ToList();
            foreach (var old in (settings.Fans ?? new List<FanRule>()).Where(f => !fans.Any(c => c.Id == f.Id))) fans.Add(new Component { Id = old.Id, Name = old.Name + ProstoDesk.UiText.T(" (датчик недоступний)"), Fan = new FanInfo() });
            foreach (var fan in fans)
            {
                var rule = (settings.Fans ?? new List<FanRule>()).FirstOrDefault(f => f.Id == fan.Id) ?? new FanRule { Id = fan.Id, Name = fan.Name, CpuCooling = fan.Fan.CpuCooling };
                var rpm = fan.Metrics.FirstOrDefault(m => m.Unit == "RPM");
                int n = grid.Rows.Add(rule.Enabled, ComponentSummary.DisplayName(fan), rpm?.Value?.ToString("0") ?? "—", rpm?.Value.HasValue == true ? ProstoDesk.UiText.T("Доступний") : rpm?.UnavailableReason ?? ProstoDesk.UiText.T("Немає даних"), rule.Name, rule.CpuCooling, rule.CriticalAfterHours.ToString(CultureInfo.CurrentCulture)); grid.Rows[n].Tag = fan.Id; grid.Rows[n].Cells["source"].ToolTipText = fan.Name + "\r\n" + fan.Id;
            }
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft };
            var save = new Button { Text = ProstoDesk.UiText.T("Зберегти"), AutoSize = true }; save.Click += (s, e) => {
                try
                {
                    grid.EndEdit(); var result = new List<FanRule>();
                    foreach (DataGridViewRow row in grid.Rows)
                    {
                        double hours; string text = Convert.ToString(row.Cells["hours"].Value).Replace(',', '.');
                        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out hours) || double.IsNaN(hours) || double.IsInfinity(hours) || hours < 1.0 / 60 || hours > 168) throw new ArgumentException(ProstoDesk.UiText.T("Час Alert має бути від 1 хвилини до 168 годин."));
                        string name = Convert.ToString(row.Cells["alias"].Value).Trim(); if (name.Length == 0 || name.Length > 256) throw new ArgumentException(ProstoDesk.UiText.T("Назва вентилятора: 1–256 символів."));
                        result.Add(new FanRule { Id = (string)row.Tag, Enabled = Convert.ToBoolean(row.Cells["enabled"].Value), Name = name, CpuCooling = Convert.ToBoolean(row.Cells["cpu"].Value), CriticalAfterHours = hours });
                    }
                    Result = result; DialogResult = DialogResult.OK; Close();
                }
                catch (Exception ex) { MessageBox.Show(ex.Message); }
            };
            buttons.Controls.Add(save); buttons.Controls.Add(new Button { Text = ProstoDesk.UiText.T("Скасувати"), DialogResult = DialogResult.Cancel, AutoSize = true });
            Controls.Add(grid); Controls.Add(info); Controls.Add(buttons); AcceptButton = save;
        }
    }
}