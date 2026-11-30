using System;
using HardwareAgent;
internal static class UpdateStageHarness
{
    public static int Main(string[] args)
    {
        try
        {
            // Minimal Linux Mono package has no machine.config WebRequest prefix registration.
            if (Type.GetType("Mono.Runtime") != null)
            {
                var creator = typeof(System.Net.WebRequest).Assembly.GetType("System.Net.HttpRequestCreator");
                System.Net.WebRequest.RegisterPrefix("http", (System.Net.IWebRequestCreate)Activator.CreateInstance(creator, true));
                System.Net.WebRequest.DefaultWebProxy = null;
            }
            var settings = new AgentSettings { ServerUrl=args[0], ClientId="test-device", ClientKey="test-key" };
            var release=AgentUpdates.Latest(settings).GetAwaiter().GetResult();
            string path=AgentUpdates.Stage(settings,release,null).GetAwaiter().GetResult();
            Console.WriteLine("STAGED: "+path);return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.ToString());return 1;}
    }
}