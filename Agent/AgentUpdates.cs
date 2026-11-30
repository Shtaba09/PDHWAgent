using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace HardwareAgent
{
    internal sealed class UpdateRelease
    {
        internal Version Version;
        internal string Sha256;
        internal long Size;
        internal static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        internal static UpdateRelease Parse(JObject value)
        {
            Version version; string sha = (string)value["sha256"]; long size = (long?)value["size"] ?? 0;
            if (!System.Version.TryParse((string)value["version"], out version) || size < 1 || size > AgentUpdates.MaxPackage || sha == null || !System.Text.RegularExpressions.Regex.IsMatch(sha, "^[a-f0-9]{64}$") || ((string)value["downloadPath"] != "/updates/package" && (string)value["downloadPath"] != "/updates/hardware/windows/package")) throw new IOException(ProstoDesk.UiText.T("Сервер повернув некоректний опис оновлення"));
            return new UpdateRelease { Version = Normalize(version), Sha256 = sha, Size = size };
        }
    }
    internal static class AgentUpdates
    {
        internal const long MaxPackage = 100L * 1024 * 1024;
        internal static Version CurrentVersion => UpdateRelease.Normalize(Assembly.GetExecutingAssembly().GetName().Version);
        internal static Uri Endpoint(string server, string path)
        {
            string normalized = ServerClient.NormalizeUrl(server);
            if (path != "/updates/latest" && path != "/updates/package") throw new IOException(ProstoDesk.UiText.T("Некоректний шлях оновлення"));
            return new Uri(normalized + "/api/v1/agents" + path);
        }

        private static HttpWebRequest Request(AgentSettings settings, string path)
        {
            var bridge=PDeskUpdates.Read();if((bool?)bridge?["enabled"]==true)return PDeskUpdates.Request(bridge,path);
            string key = settings.ClientKey; if (string.IsNullOrEmpty(key)) throw new IOException(ProstoDesk.UiText.T("Спочатку зареєструйте цей ПК на сервері HardwareAgent"));
            var request = (HttpWebRequest)WebRequest.Create(Endpoint(settings.ServerUrl, path));
            request.AllowAutoRedirect = false; request.Method = "GET"; request.Headers["Authorization"] = "Bearer " + key;
            request.Headers["X-HardwareAgent-ClientId"] = settings.ClientId;
            request.Timeout = 15000; request.ReadWriteTimeout = 15000;
            return request;
        }
        internal static async Task<UpdateRelease> Latest(AgentSettings settings)
        {
            var request = Request(settings, "/updates/latest");
            using (var timer = new CancellationTokenSource(15000))
            using (timer.Token.Register(request.Abort))
            using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new IOException(ProstoDesk.UiText.T("Сервер не повернув опис оновлення"));
                using (var input = response.GetResponseStream())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[4096]; int n;
                    while ((n = await input.ReadAsync(buffer, 0, buffer.Length, timer.Token).ConfigureAwait(false)) > 0) { if (memory.Length + n > 16384) throw new IOException(ProstoDesk.UiText.T("Опис оновлення завеликий")); memory.Write(buffer, 0, n); }
                    return UpdateRelease.Parse(JObject.Parse(System.Text.Encoding.UTF8.GetString(memory.ToArray())));
                }
            }
        }
        internal static string Explain(Exception ex)
        {
            var web = ex as WebException; var response = web?.Response as HttpWebResponse;
            if (response != null) { int status = (int)response.StatusCode; response.Dispose(); if (status == 404) return ProstoDesk.UiText.T("Дистрибутив ще не завантажено в /home/hardware/HardwareAgentWin/PDeskHardwareUpdate.zip або сервер потребує оновлення для підтримки оновлень агента."); if (status == 401) return ProstoDesk.UiText.T("Сервер не підтвердив збережений ключ цього ПК."); if (status == 412) return ProstoDesk.UiText.T("Дистрибутив змінився. Перевірте оновлення ще раз."); if (status == 503) return ProstoDesk.UiText.T("Сервер не може прочитати дистрибутив: перевірте ZIP та права читання."); }
            return ex is UnauthorizedAccessException ? ProstoDesk.UiText.T("Немає прав на папку HardwareAgent. Потрібен запуск від адміністратора.") : ex.Message;
        }
        internal static string EntryPath(string root, string entry)
        {
            string relative = entry.Replace('\\', '/');
            if (relative.StartsWith("/", StringComparison.Ordinal) || relative.Contains(":")) throw new IOException("Неприпустимий шлях у ZIP");
            foreach (string part in relative.TrimEnd(new char[] { '/' }).Split('/'))
                if (System.Text.RegularExpressions.Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) || part.IndexOfAny(new char[] { '<', '>', '"', '|', '?', '*', '\0' }) >= 0 || part.Length == 0 || part == "." || part == ".." || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)) throw new IOException(ProstoDesk.UiText.T("Неприпустимий шлях у ZIP"));
            string fullRoot = Path.GetFullPath(root).TrimEnd(new char[] { '\\', '/' }) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new IOException(ProstoDesk.UiText.T("ZIP виходить за папку оновлення"));
            return path;
        }
        private static void NoReparse(string path)
        {
            if ((Directory.Exists(path) || File.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException(ProstoDesk.UiText.T("Оновлення через посилання файлової системи не підтримується"));
        }
        internal static async Task<string> Stage(AgentSettings settings, UpdateRelease release, IProgress<string> progress)
        {
            string root = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory), stage = Path.Combine(root, "_update-download-" + Guid.NewGuid().ToString("N"));
            string zip = Path.Combine(stage, "package.zip"), payload = Path.Combine(stage, "files"), upd = Path.Combine(root, "upd");
            NoReparse(root); NoReparse(upd); NoReparse(Path.Combine(root, "_update-backup")); NoReparse(Path.Combine(root, "HardwareAgent-update.lock"));
            using (var updateLock = new FileStream(Path.Combine(root, "HardwareAgent-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                Directory.CreateDirectory(payload);
                try
                {
                    var request = Request(settings, "/updates/package"); request.Headers["If-Match"] = "\"" + release.Sha256 + "\"";
                    using (var timer = new CancellationTokenSource(180000))
                    using (timer.Token.Register(request.Abort))
                    using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if (response.StatusCode != HttpStatusCode.OK) throw new IOException(ProstoDesk.UiText.T("Не вдалося завантажити пакет"));
                        long total = 0; var buffer = new byte[65536]; int n;
                        while ((n = await input.ReadAsync(buffer, 0, buffer.Length, timer.Token).ConfigureAwait(false)) > 0)
                        {
                            total += n; if (total > release.Size || total > MaxPackage) throw new IOException(ProstoDesk.UiText.T("Пакет перевищив заявлений розмір"));
                            await output.WriteAsync(buffer, 0, n, timer.Token).ConfigureAwait(false); progress?.Report(ProstoDesk.UiText.T("Завантаження: ") + (total * 100 / release.Size) + "%");
                        }
                        if (total != release.Size) throw new IOException(ProstoDesk.UiText.T("Дистрибутив завантажено не повністю"));
                    }
                    using (var sha = SHA256.Create())
                    using (var input = File.OpenRead(zip)) if (BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant() != release.Sha256) throw new IOException(ProstoDesk.UiText.T("Контрольна сума пакета не збігається. Оновлення скасовано"));
                    progress?.Report(ProstoDesk.UiText.T("Перевірка та підготовка файлів…"));
                    using (var zipInput = File.OpenRead(zip))
                    using (var archive = new ZipArchive(zipInput, ZipArchiveMode.Read))
                    {
                        if (archive.Entries.Count < 1 || archive.Entries.Count > 256) throw new IOException(ProstoDesk.UiText.T("Некоректна кількість файлів"));
                        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total = 0;
                        foreach (var entry in archive.Entries)
                        {
                            string name = entry.FullName.Replace('\\', '/');
                            if (!names.Add(name) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & 0x400) != 0) throw new IOException(ProstoDesk.UiText.T("Дублікати або посилання в ZIP"));
                            total = checked(total + entry.Length); if (total > 256L * 1024 * 1024) throw new IOException(ProstoDesk.UiText.T("Розпакований дистрибутив завеликий"));
                            string target = EntryPath(payload, name);
                            if (name.EndsWith("/", StringComparison.Ordinal)) { Directory.CreateDirectory(target); continue; }
                            Directory.CreateDirectory(Path.GetDirectoryName(target));
                            using (var input = entry.Open())
                            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                var buffer = new byte[65536]; long written = 0; int n;
                                while ((n = input.Read(buffer, 0, buffer.Length)) > 0) { written += n; if (written > entry.Length) throw new IOException(ProstoDesk.UiText.T("Некоректний розмір ZIP-файла")); output.Write(buffer, 0, n); }
                                if (written != entry.Length) throw new IOException(ProstoDesk.UiText.T("ZIP-файл неповний"));
                            }
                        }
                    }
                    foreach (string required in new[] { "HardwareAgent.exe", "Newtonsoft.Json.dll", "Update-HardwareAgent.ps1", "update.cmd", "update.json" }) if (!File.Exists(Path.Combine(payload, required))) throw new IOException("У пакеті немає " + required);
                    if (new FileInfo(Path.Combine(payload, "update.json")).Length > 8192) throw new IOException("Опис пакета завеликий");
                    var manifest = JObject.Parse(File.ReadAllText(Path.Combine(payload, "update.json")));
                    Version declared, executable;
                    if ((int?)manifest["schemaVersion"] != 1 || !Version.TryParse((string)manifest["version"], out declared) || UpdateRelease.Normalize(declared) != release.Version || !Version.TryParse(FileVersionInfo.GetVersionInfo(Path.Combine(payload, "HardwareAgent.exe")).FileVersion, out executable) || UpdateRelease.Normalize(executable) != release.Version) throw new IOException("Версія EXE не відповідає опису оновлення");
                    string old = null;
                    if (Directory.Exists(upd)) { old = Path.Combine(root, "_update-backup", "staged-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Path.GetDirectoryName(old)); Directory.Move(upd, old); }
                    try { Directory.Move(payload, upd); } catch { if (old != null && !Directory.Exists(upd)) Directory.Move(old, upd); throw; }
                    return Path.Combine(upd, "Update-HardwareAgent.ps1");
                }
                finally { try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { } }
            }
        }
        internal static void RunInstaller(string path)
        {
            string arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + path + "\"";
            using (var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"), arguments) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(path) }))
                if (child == null) throw new IOException(ProstoDesk.UiText.T("Не вдалося запустити оновлення"));
        }
    }
}