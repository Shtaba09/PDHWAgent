using System;
using System.IO;
using Newtonsoft.Json;
using HardwareAgent;
internal static class AgentDefaultsTests
{
    internal static void Run(Action<bool,string> check)
    {
        string dir=Path.Combine(Path.GetTempPath(),"agent-defaults-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try {
            check(AgentDefaults.LoadNew(dir).ServerUrl=="","Missing default keeps normal interactive setup");
            string path=Path.Combine(dir,"default");
            File.WriteAllText(path,"{\"server\":\"http://192.168.0.192:8080/\",\"password\":\"пароль \\\"123\\\"\",\"ClientId\":\"do-not-copy\",\"ClientKey\":\"do-not-copy\"}");
            byte[] before=File.ReadAllBytes(path);var first=AgentDefaults.LoadNew(dir);var second=AgentDefaults.LoadNew(dir);
            check(first.ServerUrl=="http://192.168.0.192:8080"&&first.EnrollmentToken=="пароль \"123\"","Extensionless UTF-8 template applies normalized server and exact plaintext password");
            check(first.ClientId!=second.ClientId&&first.ClientId!="do-not-copy"&&first.ClientKey=="","Each PC gets its own identity; template cannot import client ID or key");
            check(Convert.ToBase64String(before)==Convert.ToBase64String(File.ReadAllBytes(path)),"Reading deployment template does not rewrite it");
            string stored=JsonConvert.SerializeObject(first);var restored=JsonConvert.DeserializeObject<AgentSettings>(stored);
            check(!stored.Contains("пароль")&&restored.EnrollmentToken==first.EnrollmentToken,"Imported password uses existing encrypted settings persistence");
            File.WriteAllText(path,"{\"server\":\"\",\"password\":\"\"}");check(AgentDefaults.LoadNew(dir).ServerUrl=="","Empty shipped template does not enable a server");
            File.WriteAllText(path,"{\"server\":42,\"password\":\"private-secret\"}");bool rejected=false;
            try {AgentDefaults.LoadNew(dir);} catch(InvalidDataException ex){rejected=!ex.Message.Contains("private-secret");}check(rejected,"Wrong template field types rejected without revealing password");
            File.WriteAllText(path,"{invalid private-secret");rejected=false;try{AgentDefaults.LoadNew(dir);}catch(InvalidDataException ex){rejected=!ex.Message.Contains("private-secret");}check(rejected,"Malformed JSON error does not echo template contents");
            File.WriteAllText(path,"{\"server\":\"ftp://host\",\"password\":\"private-secret\"}");rejected=false;try{AgentDefaults.LoadNew(dir);}catch(InvalidDataException){rejected=true;}check(rejected,"Invalid default server protocol rejected");
        }finally{Directory.Delete(dir,true);}
    }
}