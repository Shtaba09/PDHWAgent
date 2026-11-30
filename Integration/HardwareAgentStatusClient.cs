using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

// Copy this file into ProstoDesk; NET Framework 4.8, System.Core, no agent DLL required.
public static class HardwareAgentStatusClient
{
    public static async Task<string> ReadJsonAsync(int timeoutMilliseconds = 2000)
    {
        if (timeoutMilliseconds < 1 || timeoutMilliseconds > 30000) throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
        using (var pipe = new NamedPipeClientStream(".", "HardwareAgent.Status.v1", PipeDirection.In, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous))
        {
            await pipe.ConnectAsync(timeoutMilliseconds).ConfigureAwait(false);
            using (var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true))
            {
                Task<string> read = reader.ReadLineAsync();
                if (await Task.WhenAny(read, Task.Delay(timeoutMilliseconds)).ConfigureAwait(false) != read) {
                    pipe.Dispose();
                    try { await read.ConfigureAwait(false); } catch (IOException) { } catch (ObjectDisposedException) { }
                    throw new TimeoutException("Hardware Agent did not return local status in time.");
                }
                string json = await read.ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) throw new IOException("Hardware Agent returned an empty status.");
                return json;
            }
        }
    }
}