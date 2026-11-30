using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
namespace HardwareAgent
{
    internal static class Storage
    {
        public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HardwareAgent");
        public static string ConfigPath => Path.Combine(Root, "settings.json");
        public static void Write(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(value, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak"); else File.Move(temp, path);
        }
        public static T Read<T>(string path, Func<T> fallback) where T : class
        {
            foreach (string file in new[] { path, path + ".bak" })
            {
                if (!File.Exists(file)) continue;
                try { return JsonConvert.DeserializeObject<T>(File.ReadAllText(file, Encoding.UTF8)) ?? fallback(); }
                catch (Exception ex) { Log("JSON " + Path.GetFileName(file) + ": " + ex.Message); }
            }
            return fallback();
        }
        public static string EndpointDirectory(string url)
        {
            using (var hash = SHA256.Create())
                return Path.Combine(Root, "servers", BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", ""));
        }
        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Root);
                string path = Path.Combine(Root, "agent.log");
                if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024) { File.Copy(path, path + ".1", true); File.Delete(path); }
                File.AppendAllText(path, DateTime.UtcNow.ToString("o") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* Logging must not interrupt monitoring. */ }
        }
    }
    internal sealed class Outbox
    {
        private readonly string directory;
        public int Dropped { get; private set; }
        public Outbox(string endpoint)
        {
            directory = Path.Combine(Storage.EndpointDirectory(endpoint), "outbox");
            Directory.CreateDirectory(directory);
        }
        public int Count => Directory.GetFiles(directory, "*.json").Length;
        public void Add(Telemetry sample)
        {
            string path = Path.Combine(directory, sample.ObservedUtc.Ticks.ToString("D19") + "_" + sample.EventId + ".json");
            Storage.Write(path, sample);
            var files = Directory.GetFiles(directory, "*.json").OrderBy(x => x).ToList();
            long size = files.Sum(x => new FileInfo(x).Length);
            while (files.Count > 5000 || size > 20 * 1024 * 1024)
            {
                string first = files[0]; size -= new FileInfo(first).Length; File.Delete(first); files.RemoveAt(0); Dropped++;
            }
        }
        public string[] Pending() => Directory.GetFiles(directory, "*.json").OrderBy(x => x).Take(100).ToArray();
        public static Telemetry Read(string path)
        {
            var obj = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (obj.GetValue("EventId", StringComparison.OrdinalIgnoreCase) == null) throw new InvalidDataException(ProstoDesk.UiText.T("Запис черги не містить EventId; автоматичний новий ID не створюється"));
            var sample = obj.ToObject<Telemetry>();
            if (sample == null || string.IsNullOrWhiteSpace(sample.EventId) || string.IsNullOrWhiteSpace(sample.ClientId) || sample.ObservedUtc == DateTime.MinValue || sample.Components == null) throw new InvalidDataException(ProstoDesk.UiText.T("Пошкоджені обов’язкові поля запису черги"));
            sample.Components = ComponentDeduplicator.Merge(sample.Components);
            return sample;
        }
        public static void Acknowledge(string path) { File.Delete(path); }
    }
}