using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace HardwareAgent
{
    public static class AgentDefaults
    {
        public static AgentSettings LoadNew(string directory)
        {
            var settings = new AgentSettings();
            string path = Path.Combine(directory, "default");
            if (!File.Exists(path)) return settings;
            if (new FileInfo(path).Length > 65536) throw new InvalidDataException(ProstoDesk.UiText.T("Файл default завеликий (максимум 64 КБ)."));
            string text = File.ReadAllText(path, Encoding.UTF8);
            try { return Apply(settings, JObject.Parse(text)); }
            catch (JsonException) { throw new InvalidDataException(ProstoDesk.UiText.T("Файл default має містити JSON-об’єкт з текстовими полями server і password. Перевірте лапки та коми.")); }
        }
        private static AgentSettings Apply(AgentSettings settings, JObject obj)
        {
            var server = obj.GetValue("server", StringComparison.OrdinalIgnoreCase);
            var password = obj.GetValue("password", StringComparison.OrdinalIgnoreCase);
            if ((server != null && server.Type != JTokenType.String) || (password != null && password.Type != JTokenType.String))
                throw new InvalidDataException(ProstoDesk.UiText.T("У файлі default поля server і password мають бути текстом у подвійних лапках."));
            string endpoint = (string)server ?? "";
            if (!string.IsNullOrWhiteSpace(endpoint)) {
                try { settings.ServerUrl = ServerClient.NormalizeUrl(endpoint); }
                catch (ArgumentException) { throw new InvalidDataException(ProstoDesk.UiText.T("У файлі default вкажіть server у форматі http://IP:порт або https://адреса без пароля, параметрів та #.")); }
            }
            // Plaintext template is deliberately separate from the DPAPI-protected local settings format.
            settings.EnrollmentToken = (string)password ?? "";
            return settings;
        }
    }
}