"""Read-only Windows PE audit. Python3 stdlib, no EXE execution.
Usage: python verify_exe_resources.py HardwareAgent.exe [path/to/agent.ico]
"""
import struct
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def resources(path):
    data=Path(path).read_bytes()
    def u16(p):return struct.unpack_from('<H',data,p)[0]
    def u32(p):return struct.unpack_from('<I',data,p)[0]
    pe=u32(0x3c)
    if data[:2]!=b'MZ' or data[pe:pe+4]!=b'PE\0\0':raise ValueError('Not a PE file')
    coff=pe+4;opt=coff+20;magic=u16(opt);table=opt+u16(coff+16)
    directory=opt+(112 if magic==0x20b else 96);resource_rva=u32(directory+16)
    sections=[]
    for i in range(u16(coff+2)):
        s=table+i*40
        sections.append((u32(s+12),max(u32(s+8),u32(s+16)),u32(s+20)))
    def offset(rva,size=1):
        for va,length,raw in sections:
            if va<=rva and rva+size<=va+length:
                p=raw+rva-va
                if p+size<=len(data):return p
        raise ValueError('Resource RVA outside file')
    root=offset(resource_rva);result={};seen=set()
    def walk(rel,keys):
        if len(keys)>3 or rel in seen:raise ValueError('Invalid resource directory')
        seen.add(rel);p=root+rel
        for i in range(u16(p+12)+u16(p+14)):
            entry=p+16+i*8;name,target=u32(entry),u32(entry+4)
            if name&0x80000000:
                q=root+(name&0x7fffffff);count=u16(q);name=data[q+2:q+2+2*count].decode('utf-16le')
            if target&0x80000000:walk(target&0x7fffffff,keys+(name,))
            else:
                q=root+target;rva,size=u32(q),u32(q+4);start=offset(rva,size)
                result[keys+(name,)]=data[start:start+size]
    walk(0,())
    return result


def verify(executable,icon=None):
    entries=resources(executable)
    manifests=[v for k,v in entries.items() if k[0]==24 and k[1]==1]
    if not manifests:raise ValueError('Missing RT_MANIFEST resource #1')
    for manifest in manifests:
        root=ET.fromstring(manifest)
        node=root.find('.//{urn:schemas-microsoft-com:asm.v3}requestedExecutionLevel')
        if node is None or node.get('level')!='requireAdministrator' or node.get('uiAccess')!='false':raise ValueError('Incorrect UAC execution level')
    groups=[v for k,v in entries.items() if k[0]==14]
    images={k[1]:v for k,v in entries.items() if k[0]==3}
    if not groups or not images:raise ValueError('Missing application icon resources')
    expected=[]
    if icon:
        ico=Path(icon).read_bytes();count=struct.unpack_from('<H',ico,4)[0]
        for i in range(count):
            size,start=struct.unpack_from('<II',ico,6+i*16+8);expected.append(ico[start:start+size])
    for group in groups:
        reserved,kind,count=struct.unpack_from('<HHH',group)
        if reserved or kind!=1 or len(group)!=6+count*14:raise ValueError('Invalid group icon')
        actual=[]
        for i in range(count):
            size,identifier=struct.unpack_from('<IH',group,6+i*14+8)
            if identifier not in images or len(images[identifier])!=size:raise ValueError('Missing/mismatched icon image')
            actual.append(images[identifier])
        if expected and actual!=expected:raise ValueError('Embedded icon differs from source ICO')
    if not any(k[0]==16 for k in entries):raise ValueError('Missing version resource')
    return len(images)

if __name__=='__main__':
    count=verify(sys.argv[1],sys.argv[2] if len(sys.argv)>2 else None)
    print('PASS: embedded requireAdministrator manifest #1, version resource and '+str(count)+' icon images verified')