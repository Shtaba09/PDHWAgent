using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HardwareAgent
{
    internal static class DriverInstallation
    {
        private const string InstallerHash = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
        private static string PromptMarker => Path.Combine(Storage.Root, "pawnio-prompt-v1.txt");

        internal static string InstalledVersion()
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
                return key?.GetValue("DisplayVersion") as string;
        }

        // Must run before constructing MainForm/LibreHardwareMonitor: it caches driver availability.
        internal static void OfferOnFirstLaunch()
        {
            if (!string.IsNullOrWhiteSpace(InstalledVersion()) || File.Exists(PromptMarker)) return;
            var answer = MessageBox.Show(ProstoDesk.UiText.T("Для читання температур CPU і плати потрібен драйвер PawnIO.\r\n\r\nВстановити його зараз? Відкриється офіційний установник.\r\nЯкщо відмовитися, встановлення буде доступне у вікні агента."),
                ProstoDesk.UiText.T("Hardware Agent — драйвер датчиків"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (answer == DialogResult.No || Install(null, false))
            {
                Directory.CreateDirectory(Storage.Root);
                File.WriteAllText(PromptMarker, DateTime.UtcNow.ToString("o"));
            }
        }

        internal static async Task InstallFromWindow(Form owner)
        {
            if (!string.IsNullOrWhiteSpace(InstalledVersion()))
            {
                MessageBox.Show(owner, ProstoDesk.UiText.T("PawnIO уже встановлено (") + InstalledVersion() + ProstoDesk.UiText.T("). Якщо його встановлено під час роботи агента, повністю закрийте агента через трей і запустіть знову."), ProstoDesk.UiText.T("Драйвер датчиків"));
                return;
            }
            if (MessageBox.Show(owner, ProstoDesk.UiText.T("Відкрити установник PawnIO? Після встановлення потрібно повністю закрити агента через «Вийти» у треї та запустити знову."),
                ProstoDesk.UiText.T("Драйвер датчиків"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            owner.Enabled = false;
            try { await Task.Run(() => Install(null, true)); }
            finally { owner.Enabled = true; owner.Activate(); }
        }

        private static bool Install(IWin32Window owner, bool restartAgent)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "drivers", "PawnIO_setup.exe");
                if (!File.Exists(path)) throw new FileNotFoundException(ProstoDesk.UiText.T("Установника немає. Перенесіть всю папку збірки, включно з drivers\\PawnIO_setup.exe."));
                using (var hash = SHA256.Create())
                using (var stream = File.OpenRead(path))
                    if (BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") != InstallerHash)
                        throw new InvalidOperationException(ProstoDesk.UiText.T("Файл установника PawnIO змінений або пошкоджений. Відновіть його з архіву проєкту."));
                int code;
                using (var process = Process.Start(new ProcessStartInfo(path, "-install") { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(path) }))
                {
                    if (process == null) throw new InvalidOperationException(ProstoDesk.UiText.T("Не вдалося запустити установник."));
                    process.WaitForExit(); code = process.ExitCode;
                }
                Storage.Log("PawnIO setup exit code: " + code);
                if (code != 0 && code != 3010) throw new InvalidOperationException(ProstoDesk.UiText.T("Установник завершився з кодом ") + code + ProstoDesk.UiText.T(". Драйвер не підтверджено; спробуйте ще раз кнопкою «Драйвер датчиків»."));
                if (string.IsNullOrWhiteSpace(InstalledVersion())) throw new InvalidOperationException(ProstoDesk.UiText.T("Установник завершив роботу, але реєстрацію PawnIO не знайдено. Перевірте результат встановлення."));
                if (code == 3010)
                    MessageBox.Show(owner, ProstoDesk.UiText.T("PawnIO встановлено. Потрібне перезавантаження Windows для застосування драйвера."), ProstoDesk.UiText.T("Драйвер датчиків"));
                else if (restartAgent)
                    MessageBox.Show(owner, ProstoDesk.UiText.T("PawnIO встановлено. Повністю закрийте агента через «Вийти» у треї та запустіть знову для читання температур."), ProstoDesk.UiText.T("Драйвер датчиків"));
                return true;
            }
            catch (Exception ex)
            {
                Storage.Log("PawnIO installation: " + ex);
                MessageBox.Show(owner, ex.Message, ProstoDesk.UiText.T("Драйвер датчиків"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
    }
}