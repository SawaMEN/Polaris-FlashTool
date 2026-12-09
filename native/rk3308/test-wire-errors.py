#!/usr/bin/env python3
"""Verify the C parser rejects malformed, out-of-order and write-like frames."""
import struct
import subprocess
import sys
import zlib

def frame(op,seq,data=b'',status=0,reserved=0):
    h=struct.pack('<4sBBBBIII',b'PRK1',1,op,status,reserved,seq,len(data),zlib.crc32(data))
    return h+struct.pack('<I',zlib.crc32(h))+data

def run(data):
    return subprocess.run(sys.argv[1:]+['serve-test'],input=data,capture_output=True,timeout=10)

hello=frame(1,1)
geometry=frame(2,2)
prefix=frame(1,1,struct.pack('<II',3,1))+frame(2,2,struct.pack('<IIIII',536870912,4096,224,262144,0))
for request in [hello[:5],hello[:-1],hello[:20]+b'xxxx',frame(1,2),frame(1,1,status=1),frame(1,1,reserved=1),frame(1,1,b'123456789')]:
    p=run(request)
    assert p.returncode!=0 and not p.stdout
p=run(frame(2,1))
assert p.returncode!=0 and p.stdout==frame(2,1,status=2)
for op,data,status in [(1,b'',2),(5,struct.pack('<II',131071,2),2),(3,struct.pack('<II',0,33),2),(4,struct.pack('<II',2047,2),2),(255,b'',1)]:
    p=run(hello+geometry+frame(op,3,data)+frame(3,4,struct.pack('<II',0,1)))
    assert p.returncode!=0 and p.stdout==prefix+frame(op,3,status=status)
p=run(hello+geometry+frame(3,4,struct.pack('<II',0,1)))
assert p.returncode!=0 and p.stdout==prefix
p=run(hello+geometry+frame(5,3,struct.pack('<II',7,1)))
assert p.returncode==0 and p.stdout==prefix+frame(5,3,struct.pack('<IIIIII',7,1,1,1,1,1))
p=run(hello+geometry+frame(6,3))
expected=struct.pack('<IIQQQ',1,1,100663296,0x40000000,134217728)+bytes(240)
assert p.returncode==0 and p.stdout==prefix+frame(6,3,expected)
p=run(hello+geometry+frame(6,3,b'x'))
assert p.returncode!=0 and p.stdout==prefix+frame(6,3,status=1)
rows=[]
for block in range(5):
    for page in (block*64,block*64+63):
        row=[page,0,0,0,0,0,0,0,0,0]
        if block==0: row[1]=row[5]=3;row[9]=0xffffffff
        elif block==1: row[1:4]=[1,2,2];row[5:8]=[1,2,2]
        elif block==2: row[1]=2;row[4]=1;row[9]=0xffffffff
        elif block==3: row[9]=1
        rows.append(struct.pack('<10I',*row))
p=run(hello+geometry+frame(7,3,struct.pack('<II',0,5))+frame(4,4,struct.pack('<II',0,1)))
assert p.returncode==0 and p.stdout==prefix+frame(7,3,b''.join(rows))+frame(4,4,b'\x01')
for first,count in [(0,0),(0,33),(2047,2),(2048,1)]:
    p=run(hello+geometry+frame(7,3,struct.pack('<II',first,count)))
    assert p.returncode!=0 and p.stdout==prefix+frame(7,3,status=2)
print('PRK1 strict parser, memory, ECC and block health tests passed')
