from pathlib import Path
import os,subprocess
a=Path(__file__).resolve().parents[1];r=a.parent;w=Path(os.environ.get('PROSTODESK_BUILD_RUNTIME','/workspace/scratch/fed3060ec8a4'));v=r/'verification';v.mkdir(exist_ok=True)
mono=w/'mono_root/usr/bin/mono';mcs=w/'mono_root/usr/lib/mono/4.5/mcs.exe';refs=w/'net48-reference/build/.NETFramework/v4.8'
env=os.environ.copy();env.update(MONO_CFG_DIR=str(w/'mono_root/etc'),MONO_PATH=str(w/'mono_root/usr/lib/mono/4.5')+':'+str(w/'mono-facade-cache/usr/lib/mono/4.5/Facades')+':'+str(r/'Portable'),LD_LIBRARY_PATH=str(w/'gdiplus_root/usr/lib')+':'+str(w/'mono_root/usr/lib'))
framework=['mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Management','System.Security','System.Net.Http','System.IO.Compression','System.IO.Compression.FileSystem','System.Xml','System.Runtime.Serialization','Microsoft.CSharp']
common=[str(mono),str(mcs),'-nologo','-nostdlib','-langversion:7.2','-platform:x64','-optimize+']+['-r:'+str(refs/(n+'.dll')) for n in framework]+['-r:'+str(r/'Portable'/n) for n in ['Newtonsoft.Json.dll','LibreHardwareMonitorLib.dll']]+['-r:'+str(refs/'Facades/System.Runtime.dll')]
def run(args,name):
 p=subprocess.run(args,env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True);(v/(name+'.txt')).write_text(p.stdout);print(name,p.returncode,p.stdout[-1000:]);p.check_returncode()
common += ['-resource:'+str(a.parents[1]/'Languages'/(code+'.json'))+',ProstoDesk.Text.'+code+'.json' for code in ['uk','en']]
sources=list(map(str,(a/'Agent').glob('*.cs')))
run(common+['-target:winexe','-out:'+str(v/'temp.exe'),'-win32icon:'+str(a/'assets/agent.ico')]+sources,'compile159')
run(['python3',str(a/'tools/make_native_resources.py'),str(v/'temp.exe'),str(a/'Agent/app.manifest'),str(v/'agent.res')],'resources159')
run(common+['-target:winexe','-out:'+str(r/'Portable/HardwareAgent.exe'),'-win32res:'+str(v/'agent.res')]+sources,'build159')
run(common+['-target:exe','-main:Tests','-out:'+str(a/'Tests/Agent.Tests.exe'),'-r:'+str(r/'Portable/HardwareAgent.exe')]+list(map(str,(a/'Tests').glob('*.cs'))),'compile-tests159')
run([str(mono),str(a/'Tests/Agent.Tests.exe')],'tests159')