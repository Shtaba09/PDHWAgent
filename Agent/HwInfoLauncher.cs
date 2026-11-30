using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace HardwareAgent
{
    public static class HwInfoStartup
    {
        private static readonly Dictionary<string, string> Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            {"SensorsOnly","1"}, {"OpenSensors","1"}, {"OpenSystemSummary","0"},
            {"MinimalizeMainWnd","1"}, {"MinimalizeSensors","1"}, {"ShowWelcomeAndProgress","0"}, {"SensorsSM","1"}
        };
        public static string PatchIni(string original)
        {
            string newline = original.Contains("\r\n") ? "\r\n" : original.Contains("\n") ? "\n" : "\r\n";
            var output = new List<string>(); var missing = new HashSet<string>(Options.Keys, StringComparer.OrdinalIgnoreCase);
            bool inSettings = false, found = false;
            foreach (var line in original.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
                {
                    if (inSettings) { foreach (var key in Options.Keys.Where(k => missing.Contains(k))) output.Add(key + "=" + Options[key]); missing.Clear(); }
                    inSettings = trimmed.Equals("[Settings]", StringComparison.OrdinalIgnoreCase); found |= inSettings;
                }
                int eq = line.IndexOf('='); string keyName = eq < 0 ? "" : line.Substring(0, eq).Trim();
                if (inSettings && Options.ContainsKey(keyName)) { output.Add(keyName + "=" + Options[keyName]); missing.Remove(keyName); }
                else output.Add(line);
            }
            if (!found) output.Add("[Settings]");
            foreach (var key in Options.Keys.Where(k => missing.Contains(k))) output.Add(key + "=" + Options[key]);
            return string.Join(newline, output);
        }
        public static byte[] PatchIniBytes(byte[] original)
        {
            // Preserve opaque 8-bit INI bytes (including names/license values) by reversible Latin-1.
            Encoding encoding = Encoding.GetEncoding(28591); int skip = 0;
            if (original.Length >= 3 && original[0] == 239 && original[1] == 187 && original[2] == 191) skip = 3;
            else if (original.Length >= 2 && original[0] == 255 && original[1] == 254) { encoding = Encoding.Unicode; skip = 2; }
            else if (original.Length >= 2 && original[0] == 254 && original[1] == 255) { encoding = Encoding.BigEndianUnicode; skip = 2; }
            byte[] content = encoding.GetBytes(PatchIni(encoding.GetString(original, skip, original.Length - skip)));
            return original.Take(skip).Concat(content).ToArray();
        }
        public static void PrepareIni(string executable)
        {
            string ini = Path.ChangeExtension(executable, ".INI");
            bool existed = File.Exists(ini); byte[] old = existed ? File.ReadAllBytes(ini) : new byte[0], changed = PatchIniBytes(old);
            if (old.SequenceEqual(changed)) return;
            if (existed) File.Copy(ini, ini + ".hardware-agent-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffff") + ".bak");
            string temp = ini + ".hardware-agent-" + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, changed); if (existed) File.Replace(temp, ini, null); else File.Move(temp, ini); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        public static string ResolveExecutable(string configured, string baseDirectory)
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                string expanded = Environment.ExpandEnvironmentVariables(configured.Trim());
                string full = Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(baseDirectory, expanded));
                if (!IsHwInfoFilename(full)) throw new ArgumentException(ProstoDesk.UiText.T("Оберіть HWiNFO64.exe, HWiNFO32.exe або HWiNFOARM64.exe."));
                return full;
            }
            foreach (string folder in new[] { Path.Combine(baseDirectory, "x64"), baseDirectory, Path.Combine(baseDirectory, "HWiNFO"), Path.Combine(baseDirectory, "HWiNFO64"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HWiNFO64"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "HWiNFO64") })
                foreach (string name in new[] { "HWiNFO64.exe", "HWiNFO32.exe", "HWiNFOARM64.exe" })
                { string candidate = Path.Combine(folder, name); if (File.Exists(candidate)) return Path.GetFullPath(candidate); }
            return null;
        }
        public static bool IsHwInfoFilename(string path) => new[] { "HWiNFO64.exe", "HWiNFO32.exe", "HWiNFOARM64.exe" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
        public static string AutostartCommand(string script, string executable, bool remove)
        {
            return "$ErrorActionPreference='Stop'; & '" + script.Replace("'", "''") + "' -AgentExe '" + executable.Replace("'", "''") + "'" + (remove ? " -Remove" : "") + "; if (-not $?) { exit 1 }";
        }
        public static async Task<string> SetWindowsAutostart(bool remove)
        {
            string script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Install-Autostart.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException(ProstoDesk.UiText.T("Поруч з агентом відсутній Install-Autostart.ps1. Скопіюйте весь Portable."));
            string command = AutostartCommand(script, System.Windows.Forms.Application.ExecutablePath, remove);
            var start = new ProcessStartInfo { FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)),
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var process = Process.Start(start))
            {
                if (process == null) throw new InvalidOperationException(ProstoDesk.UiText.T("Не вдалося запустити налаштування автозавантаження."));
                Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
                if (!await Task.Run(() => process.WaitForExit(30000))) { try { process.Kill(); } catch { } throw new TimeoutException(ProstoDesk.UiText.T("Планувальник не відповів протягом 30 с. Перевірте службу Task Scheduler.")); }
                string error = await stderr; await stdout;
                if (process.ExitCode != 0) throw new InvalidOperationException(ProstoDesk.UiText.T("Не вдалося змінити автозапуск: ") + (error.Length > 2000 ? error.Substring(0, 2000) : error));
            }
            return remove ? ProstoDesk.UiText.T("Автозапуск агента вимкнено. Поточний сеанс продовжує працювати.") : ProstoDesk.UiText.T("Автозапуск агента від адміністратора ввімкнено для поточного користувача при вході у Windows. HWiNFO запускатиметься від агента за відповідною галочкою.");
        }
    }

    internal sealed class HwInfoLauncher
    {
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int informationClass, out int elevated, int length, out int returned);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        public string Status { get; private set; } = ProstoDesk.UiText.T("Автозапуск HWiNFO: не перевірено");
        private static bool? Elevated(Process process)
        {
            IntPtr token; if (!OpenProcessToken(process.Handle, 8, out token)) return null;
            try { int value, returned; return GetTokenInformation(token, 20, out value, 4, out returned) ? (bool?)(value != 0) : null; }
            finally { CloseHandle(token); }
        }
        public void StartIfRequested(AgentSettings settings)
        {
            if (!settings.UseHwInfo || !settings.StartHwInfoWithAgent) { Status = ProstoDesk.UiText.T("Автозапуск HWiNFO вимкнено"); return; }
            try
            {
                using (var current = Process.GetCurrentProcess())
                {
                    foreach (string name in new[] { "HWiNFO64", "HWiNFO32", "HWiNFOARM64" })
                    {
                        var processes = Process.GetProcessesByName(name);
                        try { foreach (var process in processes) if (!process.HasExited && process.SessionId == current.SessionId) {
                            bool? elevated = Elevated(process);
                            Status = elevated == true ? ProstoDesk.UiText.T("HWiNFO вже працює від адміністратора") : ProstoDesk.UiText.T("HWiNFO вже працює; права адміністратора не підтверджені. Закрийте його й перезапустіть агент для підвищеного запуску.");
                            return;
                        } } finally { foreach (var process in processes) process.Dispose(); }
                    }
                }
                using (var identity = WindowsIdentity.GetCurrent())
                    if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException(ProstoDesk.UiText.T("Запустіть агент від адміністратора для підвищеного запуску HWiNFO."));
                string path = HwInfoStartup.ResolveExecutable(settings.HwInfoExecutable, AppDomain.CurrentDomain.BaseDirectory);
                if (path == null || !File.Exists(path)) throw new FileNotFoundException(ProstoDesk.UiText.T("HWiNFO EXE не знайдено. Типове розташування: ") + Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "x64", "HWiNFO64.exe") + ". Або вкажіть шлях у налаштуваннях агента.");
                HwInfoStartup.PrepareIni(path);
                // CreateProcess inherits the already-elevated agent token. HWiNFO's saved INI handles tray/Sensors mode.
                using (var child = Process.Start(new ProcessStartInfo { FileName = path, WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = false, WindowStyle = ProcessWindowStyle.Minimized }))
                {
                    if (child == null) throw new InvalidOperationException(ProstoDesk.UiText.T("Не вдалося запустити HWiNFO."));
                    Status = ProstoDesk.UiText.T("HWiNFO запущено від адміністратора у Sensors/трей: ") + path;
                    Storage.Log(Status);
                }
            }
            catch (Exception ex) { Status = ProstoDesk.UiText.T("Автозапуск HWiNFO: ") + ex.Message; Storage.Log(Status); }
        }
    }
}