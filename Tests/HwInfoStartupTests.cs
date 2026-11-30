using System;
using System.IO;
using System.Linq;
using System.Text;
using HardwareAgent;
using Newtonsoft.Json;

internal static class HwInfoStartupTests
{
    internal static void Run(Action<bool,string> check)
    {
        check(ComponentSummary.DisplayName(new Component {Name="HWiNFO • GIGABYTE B560M D3H / ITE IT8689E • CPU Fan"})=="CPU Fan","UI hides long HWiNFO sensor group names");
        check(ComponentSummary.DisplayName(new Component {Name="HP WMI • CPU Fan Speed"})=="CPU Fan Speed","UI hides HP provider prefix");
        var named=new Component {Name=new string('x',100)};
        check(ComponentSummary.DisplayName(named).Length==56&&named.Name.Length==100,"UI abbreviation preserves full stored name");
        string original="; user comment\r\n[Settings]\r\nSensorsOnly=0\r\nSensorsSM=0\r\nLang=uk\r\nUserValue=keep-this\r\n[SensorNames]\r\nSensorsOnly=unrelated\r\n";
        string changed=HwInfoStartup.PatchIni(original);
        check(changed.Contains("SensorsOnly=1")&&changed.Contains("SensorsSM=1")&&changed.Contains("MinimalizeSensors=1"),"HWiNFO startup enables Sensors/tray/Shared Memory using saved INI options");
        check(changed.Contains("Lang=uk")&&changed.Contains("UserValue=keep-this")&&changed.Contains("; user comment"),"HWiNFO launch preserves unrelated language and user settings");
        check(changed.Contains("[SensorNames]\r\nSensorsOnly=unrelated"),"HWiNFO INI patch affects only the Settings section");
        check(HwInfoStartup.PatchIni(changed)==changed,"HWiNFO startup profile patch is idempotent");
        check(HwInfoStartup.PatchIni("[settings]\nsensorsonly=0\n").Contains("sensorsonly=1"),"HWiNFO INI matching is case-insensitive and preserves LF format");
        check(HwInfoStartup.PatchIni("[Other]\nX=Y").Contains("[Settings]")&&HwInfoStartup.PatchIni("").Contains("SensorsOnly=1"),"Missing HWiNFO startup section is created without deleting other sections");
        byte[] ansi=Encoding.GetEncoding(28591).GetBytes("[Settings]\r\nOpaque=\u00ff\u0098\u00e1\r\n");
        byte[] patched=HwInfoStartup.PatchIniBytes(ansi);
        check(Encoding.GetEncoding(28591).GetString(patched).Contains("Opaque=\u00ff\u0098\u00e1"),"Opaque legacy INI bytes are preserved exactly");
        byte[] utf8=Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("[Settings]\nName=Назва\n")).ToArray();
        patched=HwInfoStartup.PatchIniBytes(utf8);
        check(patched.Take(3).SequenceEqual(Encoding.UTF8.GetPreamble())&&Encoding.UTF8.GetString(patched).Contains("Name=Назва"),"UTF-8 BOM and Ukrainian INI data are preserved");
        byte[] utf16=Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("[Settings]\r\nName=Назва\r\n")).ToArray();
        patched=HwInfoStartup.PatchIniBytes(utf16);
        check(patched.Take(2).SequenceEqual(Encoding.Unicode.GetPreamble())&&Encoding.Unicode.GetString(patched).Contains("Name=Назва"),"UTF-16 INI encoding remains intact");
        check(!HwInfoStartup.IsHwInfoFilename("cmd.exe")&&HwInfoStartup.IsHwInfoFilename("HWiNFO64.EXE"),"Startup executable must be an HWiNFO executable, not arbitrary command text");
        string command=HwInfoStartup.AutostartCommand("C:\\Agent's folder\\Install-Autostart.ps1","C:\\Agent's folder\\HardwareAgent.exe",false);
        check(command.Contains("Agent''s folder")&&!command.Contains(" -Remove"),"Autostart PowerShell command safely quotes apostrophes in executable/script paths");
        check(HwInfoStartup.AutostartCommand("script","agent",true).Contains(" -Remove"),"Autostart removal uses the explicit owned-task removal switch");
        var settings=JsonConvert.DeserializeObject<AgentSettings>("{}");
        check(settings.StartHwInfoWithAgent,"HWiNFO launch is enabled by default for new/missing settings as requested");
        check(!JsonConvert.DeserializeObject<AgentSettings>("{\"StartHwInfoWithAgent\":false}").StartHwInfoWithAgent,"Explicit saved choice to disable HWiNFO launch is preserved");
        settings.StartHwInfoWithAgent=true;settings.HwInfoExecutable="HWiNFO64.exe";
        var restored=JsonConvert.DeserializeObject<AgentSettings>(JsonConvert.SerializeObject(settings));
        check(restored.StartHwInfoWithAgent&&restored.HwInfoExecutable==settings.HwInfoExecutable,"HWiNFO startup choice/path survive settings serialization");
        string dir=Path.Combine(Path.GetTempPath(),"hwinfo-startup-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try {
            string exe=Path.Combine(dir,"HWiNFO64.exe");File.WriteAllText(exe,"fixture, never launched");
            check(HwInfoStartup.ResolveExecutable("",dir)==exe&&HwInfoStartup.ResolveExecutable("HWiNFO64.exe",dir)==exe,"Installed or adjacent portable HWiNFO can be resolved without hardcoded PC paths");
            string nested=Path.Combine(dir,"x64");Directory.CreateDirectory(nested);
            string nestedExe=Path.Combine(nested,"HWiNFO64.exe");File.WriteAllText(nestedExe,"fixture, never launched");
            check(HwInfoStartup.ResolveExecutable("",dir)==nestedExe,"Default x64 HWiNFO takes precedence over adjacent older copies");
            check(HwInfoStartup.ResolveExecutable("HWiNFO64.exe",dir)==exe,"Manual executable path overrides default x64 discovery");
            check(HwInfoStartup.ResolveExecutable(Path.Combine("x64","HWiNFO64.exe"),dir)==nestedExe,"Relative manual x64 path resolves against agent folder");
            string license=Path.Combine(nested,"HWiNFO64.lic");byte[] licenseBytes={1,2,255,9};File.WriteAllBytes(license,licenseBytes);
            HwInfoStartup.PrepareIni(nestedExe);
            check(File.Exists(Path.ChangeExtension(nestedExe,".INI"))&&File.ReadAllBytes(license).SequenceEqual(licenseBytes),"Nested HWiNFO INI stays beside EXE and separate license is untouched");
            string ini=Path.ChangeExtension(exe,".INI");File.WriteAllText(ini,original,Encoding.UTF8);
            byte[] before=File.ReadAllBytes(ini);HwInfoStartup.PrepareIni(exe);
            string[] backups=Directory.GetFiles(dir,"*.bak");
            check(backups.Length==1&&File.ReadAllBytes(backups[0]).SequenceEqual(before),"HWiNFO INI is backed up byte-for-byte before changing startup options");
            HwInfoStartup.PrepareIni(exe);
            check(Directory.GetFiles(dir,"*.bak").Length==1&&Directory.GetFiles(dir,"*.tmp").Length==0,"Unchanged startup options create no repeated backups or abandoned temp files");
        } finally {Directory.Delete(dir,true);}
    }
}