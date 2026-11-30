using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProstoDesk {
 public static class UiText {
  static readonly object gate=new object();
  static readonly Dictionary<string,string> canonical=Read("uk",true);
  static readonly Dictionary<string,string> english=Read("en",true);
  static readonly Dictionary<string,string> reverse=Reverse();
  static Dictionary<string,string> selected=canonical;
  public static string Language {get;private set;}
  static UiText(){Configure(Environment.GetEnvironmentVariable("PROSTODESK_LANGUAGE")??"uk");}
  static Dictionary<string,string> Reverse(){var d=new Dictionary<string,string>(StringComparer.Ordinal);foreach(var p in canonical)if(!d.ContainsKey(p.Value))d[p.Value]=p.Key;return d;}
  public static void Configure(string language){
   if(language=="auto")language=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
   if(!ValidCode(language))language="en";
   var d=new Dictionary<string,string>(string.Equals(language,"uk",StringComparison.OrdinalIgnoreCase)?canonical:english,StringComparer.Ordinal);
   foreach(var p in Read(language,false))d[p.Key]=p.Value;
   lock(gate){selected=d;Language=language;}
  }
  public static string T(string source){if(source==null)return null;string key;if(!reverse.TryGetValue(source,out key))return source;string value;lock(gate)return selected.TryGetValue(key,out value)||english.TryGetValue(key,out value)?value:source;}
  public static string Text(string key){string value;lock(gate)return selected.TryGetValue(key,out value)||english.TryGetValue(key,out value)?value:key;}
  static bool ValidCode(string code){if(string.IsNullOrEmpty(code)||code.Length>32||!char.IsLetter(code[0]))return false;foreach(char c in code)if(!char.IsLetterOrDigit(c)&&c!='-'&&c!='_')return false;return true;}
  static Dictionary<string,string> Read(string code,bool embeddedFirst){
   if(embeddedFirst){var e=Embedded(code);if(e!=null)return e;}
   try{string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Languages",code+".json");var f=new FileInfo(path);if(f.Exists&&f.Length<=2097152)return Parse(File.ReadAllText(path,Encoding.UTF8));}catch(Exception){}
   return Embedded(code)??new Dictionary<string,string>(StringComparer.Ordinal);
  }
  static Dictionary<string,string> Embedded(string code){try{using(var s=typeof(UiText).Assembly.GetManifestResourceStream("ProstoDesk.Text."+code+".json")){if(s==null||s.Length>2097152)return null;using(var reader=new StreamReader(s,Encoding.UTF8))return Parse(reader.ReadToEnd());}}catch(Exception){return null;}}
  static void Space(string s,ref int i){while(i<s.Length&&char.IsWhiteSpace(s[i]))i++;}
  static void Expect(string s,ref int i,char c){Space(s,ref i);if(i>=s.Length||s[i++]!=c)throw new FormatException("Invalid language catalog");}
  static string Quoted(string s,ref int i){
   Expect(s,ref i,'"');var b=new StringBuilder();
   while(i<s.Length){char c=s[i++];if(c=='"')return b.ToString();if(c<32)throw new FormatException();
    if(c=='\\'){if(i>=s.Length)throw new FormatException();c=s[i++];switch(c){case '"':case '\\':case '/':break;case 'n':c='\n';break;case 'r':c='\r';break;case 't':c='\t';break;case 'b':c='\b';break;case 'f':c='\f';break;case 'u':if(i+4>s.Length)throw new FormatException();c=(char)int.Parse(s.Substring(i,4),NumberStyles.HexNumber,CultureInfo.InvariantCulture);i+=4;break;default:throw new FormatException();}}
    b.Append(c);if(b.Length>8192)throw new FormatException();
   }throw new FormatException();
  }
  static Dictionary<string,string> Parse(string s){var d=new Dictionary<string,string>(StringComparer.Ordinal);int i=0;Expect(s,ref i,'{');Space(s,ref i);if(i<s.Length&&s[i]=='}'){i++;return d;}
   while(true){string k=Quoted(s,ref i);if(k.Length>100||d.Count>=10000)throw new FormatException();Expect(s,ref i,':');string v=Quoted(s,ref i);if(d.ContainsKey(k))throw new FormatException();d.Add(k,v);Space(s,ref i);if(i<s.Length&&s[i]=='}'){i++;break;}Expect(s,ref i,',');}
   Space(s,ref i);if(i!=s.Length)throw new FormatException();return d;
  }
 }
}