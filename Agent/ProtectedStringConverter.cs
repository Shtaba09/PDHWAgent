using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
namespace HardwareAgent
{
    public sealed class ProtectedStringConverter : JsonConverter
    {
        public override bool CanConvert(Type type) => type == typeof(string);
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            string s = value as string;
            writer.WriteValue(string.IsNullOrEmpty(s) ? "" : "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser)));
        }
        public override object ReadJson(JsonReader reader, Type type, object existingValue, JsonSerializer serializer)
        {
            string s = Convert.ToString(reader.Value);
            if (string.IsNullOrEmpty(s)) return "";
            if (!s.StartsWith("dpapi:", StringComparison.Ordinal)) throw new JsonSerializationException(ProstoDesk.UiText.T("Ключ повинен бути захищений DPAPI"));
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.Substring(6)), null, DataProtectionScope.CurrentUser));
        }
    }
}