"""Combine generated icon/version resources with the UAC manifest for mcs.
python make_native_resources.py icon-version.exe app.manifest output.res
Pass output.res to mcs -win32res (without separate -win32icon/-win32manifest).
"""
import struct
import sys
from pathlib import Path
from verify_exe_resources import resources

def record(kind,name,language,data,flags=0x1030):
    return struct.pack('<IIHHHHIHHII',len(data),32,65535,kind,65535,name,0,flags,language,0,0)+data+b'\0'*((-len(data))%4)
if __name__=='__main__':
    entries=resources(sys.argv[1])
    entries={k:v for k,v in entries.items() if k[0]!=24}
    entries[(24,1,0)]=Path(sys.argv[2]).read_bytes()
    Path(sys.argv[3]).write_bytes(record(0,0,0,b'',0)+b''.join(record(*key,value) for key,value in sorted(entries.items())))