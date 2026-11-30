using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Linq;
namespace HardwareAgent
{
    public sealed class ServerRequestException : HttpRequestException
    {
        public ServerRequestException(string message) : base(message) { }
    }
    public sealed class ServerClient : IDisposable
    {
        private static readonly JsonSerializerSettings WireJson = new JsonSerializerSettings { ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver() };
        private readonly HttpClient client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 1024 * 1024 };
        public static string NormalizeUrl(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException(ProstoDesk.UiText.T("Вкажіть адресу http:// або https:// без пароля, параметрів та #"));
            return uri.AbsoluteUri.TrimEnd(new char[] { '/' });
        }
        public async Task TestConnection(string url, CancellationToken token)
        {
            using (var response = await client.GetAsync(NormalizeUrl(url) + "/api/v1/health", token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var body = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if ((int?)body["schemaVersion"] != 1) throw new InvalidOperationException(ProstoDesk.UiText.T("Непідтримувана версія API сервера"));
            }
        }
        public async Task<ServerReply> Register(AgentSettings s, CancellationToken token)
        {
            return await Post(s, "/api/v1/agents/register", new { schemaVersion = 1, clientId = s.ClientId, displayName = s.DisplayName, windowsName = Environment.MachineName, agentVersion = System.Windows.Forms.Application.ProductVersion, registrationPassword = s.EnrollmentToken }, token).ConfigureAwait(false);
        }
        public Task<ServerReply> Send(AgentSettings s, Telemetry sample, CancellationToken token) => Post(s, "/api/v1/agents/telemetry", sample, token);
        private async Task<ServerReply> Post(AgentSettings settings, string path, object body, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, NormalizeUrl(settings.ServerUrl) + path))
            {
                string key = settings.ClientKey;
                if (!string.IsNullOrWhiteSpace(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                request.Content = new StringContent(JsonConvert.SerializeObject(body, WireJson), Encoding.UTF8, "application/json");
                using (var response = await client.SendAsync(request, token).ConfigureAwait(false))
                {
                    string content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) throw new ServerRequestException(DescribeFailure((int)response.StatusCode, path, content));
                    var reply = JsonConvert.DeserializeObject<ServerReply>(content);
                    if (reply == null) throw new InvalidOperationException(ProstoDesk.UiText.T("Сервер повернув порожню відповідь"));
                    if (reply.Policy != null) reply.Policy.Validate();
                    return reply;
                }
            }
        }
        public static string DescribeFailure(int status, string path, string content)
        {
            string message = "HTTP " + status + " " + path;
            // Never log request bodies, Authorization, validation input or context.
            try
            {
                var obj = JObject.Parse(content);
                var detail = obj["detail"] as JArray;
                if (detail != null) foreach (var item in detail.Take(6))
                {
                    var loc = item["loc"] as JArray; string field = loc == null ? "body" : string.Join(".", loc.Select(x => x.ToString()));
                    string type = (string)item["type"] ?? "validation_error";
                    message += "; " + field.Substring(0, Math.Min(field.Length, 160)) + ": " + type.Substring(0, Math.Min(type.Length, 80));
                    string description = (string)item["msg"] ?? "";
                    if (description.Contains("Duplicate component ids")) message += " (повторні ID компонентів)";
                    if (description.Contains("Duplicate metric ids")) message += " (повторні ID показників)";
                }
                string error = (string)obj["error"];
                if (new[] { "Future measurement; synchronize Windows clock", "Invalid or disabled client key", "Invalid registration password/client key", "EventId reused for a different payload" }.Contains(error)) message += "; " + error;
            }
            catch (JsonException) { }
            return message;
        }
        public void Dispose() { client.Dispose(); }
    }
}