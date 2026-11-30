using System;
using System.Threading;
using System.Windows.Forms;
namespace HardwareAgent
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if(args.Length==2&&args[0]=="--restart-after-exit")
            {
                try{int parent;if(!int.TryParse(args[1],out parent))throw new ArgumentException("Invalid restart PID");DailyRestart.ResumeAfterExit(parent);}
                catch(Exception ex){Storage.Log("Daily restart helper: "+ex);}
                return;
            }
            bool created;
            using (var single = new Mutex(true, "Global\\HardwareAgent.1", out created))
            {
                if (!created) { MessageBox.Show(ProstoDesk.UiText.T("Агент уже працює. Відкрийте його іконку у треї.")); return; }
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    using (var process = System.Diagnostics.Process.GetCurrentProcess()) Storage.Log("Start: Hardware Agent 1.6.2.2; pid=" + process.Id);
                    var settings = Storage.Read(Storage.ConfigPath, () => {
                        if (System.IO.File.Exists(Storage.ConfigPath)) throw new InvalidOperationException(ProstoDesk.UiText.T("Пошкоджені settings.json та резервна копія. ID не буде створено повторно; відновіть налаштування."));
                        return AgentDefaults.LoadNew(AppDomain.CurrentDomain.BaseDirectory);
                    });
                    if (string.IsNullOrWhiteSpace(settings.ClientId)) throw new InvalidOperationException(ProstoDesk.UiText.T("Пошкоджено ID клієнта; відновіть settings.json.bak"));
                    if (!string.IsNullOrWhiteSpace(settings.ServerUrl)) settings.ServerUrl = ServerClient.NormalizeUrl(settings.ServerUrl);
                    Storage.Write(Storage.ConfigPath, settings);
                    if (settings.UseLibreHardwareMonitor)
                        DriverInstallation.OfferOnFirstLaunch();
                    using (var details = new LocalStatusServer(LocalDetails.PipeName,LocalDetails.ReadJson))
                    using (var localStatus = new LocalStatusServer()) {
                        details.Start();
                        localStatus.Start();
                        Application.Run(new MainForm(settings, Array.Exists(args, x => x == "--show")));
                    }
                }
                catch (Exception ex) { Storage.Log(ex.ToString()); MessageBox.Show(ex.Message, "Hardware Agent", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { single.ReleaseMutex(); }
            }
        }
    }
}