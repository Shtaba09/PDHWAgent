using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
namespace HardwareAgent
{
    // Uptime-based, not wall-clock based: clock/NTP changes cannot cause restart loops.
    public sealed class DailyRestartSchedule
    {
        private TimeSpan retryAfter=TimeSpan.Zero;
        public bool Due(TimeSpan uptime,bool busy)=>!busy&&uptime>=TimeSpan.FromHours(24)&&uptime>=retryAfter;
        public void Failed(TimeSpan uptime){retryAfter=uptime+TimeSpan.FromMinutes(5);}
    }
    internal static class DailyRestart
    {
        internal static void StartHelper()
        {
            string exe=System.Windows.Forms.Application.ExecutablePath;
            using(var self=Process.GetCurrentProcess())
            using(var helper=Process.Start(new ProcessStartInfo(exe,"--restart-after-exit "+self.Id){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),CreateNoWindow=true}))
            {if(helper==null)throw new IOException(ProstoDesk.UiText.T("Не вдалося запустити помічник перезапуску"));}
        }
        internal static void ResumeAfterExit(int parentId)
        {
            if(parentId<=0)throw new ArgumentException("Invalid restart parent");
            string exe=System.Windows.Forms.Application.ExecutablePath;
            try
            {
                using(var parent=Process.GetProcessById(parentId))
                {
                    if(!string.Equals(Path.GetFullPath(parent.MainModule.FileName),Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Restart parent is not this agent");
                    if(!parent.WaitForExit(60000))throw new TimeoutException(ProstoDesk.UiText.T("Агент не завершив роботу за 60 секунд; повторний процес не запускається"));
                }
            }
            catch(ArgumentException){} // Parent already exited before helper initialization.
            // The old process has exited, hence its global single-instance mutex is released.
            using(var child=Process.Start(new ProcessStartInfo(exe,"--daily-restart"){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)}))
            {if(child==null)throw new IOException(ProstoDesk.UiText.T("Не вдалося повторно запустити агент"));}
            Storage.Log("Daily restart: replacement launched; HWiNFO left running");
        }
    }
}