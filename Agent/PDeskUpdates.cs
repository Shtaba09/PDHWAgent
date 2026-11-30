using System;using System.IO;using System.Net;using System.Net.Security;using System.Security.Cryptography;using System.Text;using Newtonsoft.Json.Linq;
namespace HardwareAgent {
 internal static class PDeskUpdates {
  internal static JObject Read(){string path=Path.Combine(Storage.Root,"prostodesk-update");if(!File.Exists(path))path=Path.Combine(Storage.Root,"landesk-update");if(!File.Exists(path))return null;if(new FileInfo(path).Length>32768)throw new IOException("ProstoDesk update configuration too large");return JObject.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser)));}
  static DateTime next;static bool enabled;internal static bool Enabled {get{if(DateTime.UtcNow>=next){next=DateTime.UtcNow.AddMinutes(1);try{enabled=(bool?)Read()?["enabled"]==true;}catch{enabled=false;}}return enabled;}}
  internal static HttpWebRequest Request(JObject config,string path){
   var original=new Uri((string)config["server"]);if(original.Scheme!="wss"||original.AbsolutePath!="/ws"||original.UserInfo.Length!=0||original.Query.Length!=0||original.Fragment.Length!=0)throw new IOException("Invalid ProstoDesk endpoint");
   var request=(HttpWebRequest)WebRequest.Create(new UriBuilder("https",original.Host,original.Port,"/updates/hardware/windows"+path).Uri);
   request.AllowAutoRedirect=false;request.Timeout=15000;request.ReadWriteTimeout=15000;request.Headers["X-PDesk-Update-Protocol"]="2";request.Headers["Authorization"]="Bearer "+(string)config["key"];request.Headers["X-LanDesk-DeviceId"]=(string)config["deviceId"];
   string pin=((string)config["fingerprint"]??"").Replace(":","").Replace(" ","");
   request.ServerCertificateValidationCallback=(sender,certificate,chain,errors)=>{if(pin.Length==0)return errors==SslPolicyErrors.None;if(certificate==null||pin.Length!=64)return false;using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(certificate.GetRawCertData())).Replace("-","").Equals(pin,StringComparison.OrdinalIgnoreCase);};
   return request;
  }
 }
}