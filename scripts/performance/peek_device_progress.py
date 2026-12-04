"""Read the newest run header with a few SQLite pages, without copying the growing DB.

This is a non-transactional development observation only. Exported reports remain the
authoritative results. A checkpoint race is retried; it never restarts the app.
"""
import argparse
import json
import time
from device_common import Device

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--serial')
args=parser.parse_args()
d=Device(args.serial)

def varint(data,offset):
    value=0
    for n in range(9):
        b=data[offset];offset+=1
        if n==8:return (value<<8)|b,offset
        value=(value<<7)|(b&127)
        if b<128:return value,offset
    raise ValueError('Invalid varint')

def record(data):
    header,p=varint(data,0);types=[]
    while p<header:
        t,p=varint(data,p);types.append(t)
    p=header;values=[]
    for t in types:
        size={0:0,1:1,2:2,3:3,4:4,5:6,6:8,7:8,8:0,9:0}.get(t,(t-12)//2)
        value=data[p:p+size];p+=size
        if t==0:values.append(None)
        elif t in (8,9):values.append(t-8)
        elif 1<=t<=6:values.append(int.from_bytes(value,'big',signed=True))
        elif t>=13 and t%2:values.append(value.decode('utf-8'))
        else:values.append(value)
    return values

def read_header():
    first=d.run('exec-out','run-as','com.phototime.app','dd','if=files/performance.db','bs=4096','count=1').stdout
    assert first[:16]==b'SQLite format 3\0'
    page_size=int.from_bytes(first[16:18],'big');page_size=65536 if page_size==1 else page_size
    def page(number):
        if number==1 and page_size==4096:return first
        data=d.run('exec-out','run-as','com.phototime.app','dd','if=files/performance.db',f'bs={page_size}',f'skip={number-1}','count=1').stdout
        assert len(data)>=page_size
        # Some ADB exec-out implementations append dd's stderr statistics to stdout.
        return data[:page_size]
    def leaf(number):
        data=page(number);off=100 if number==1 else 0
        while data[off]==5:
            number=int.from_bytes(data[off+8:off+12],'big');data=page(number);off=0
        assert data[off]==13
        count=int.from_bytes(data[off+3:off+5],'big');assert count
        values=[]
        for n in range(count):
            cell=int.from_bytes(data[off+8+n*2:off+10+n*2],'big')
            length,p=varint(data,cell);_,p=varint(data,p)
            # Run headers and the small schema fit within a page; do not follow content overflow.
            assert length<=page_size-35 and p+length<=len(data)
            values.append(record(data[p:p+length]))
        return values
    schema=leaf(1);root=next(row[3] for row in schema if row[0]=='table' and row[1]=='Runs')
    return json.loads(leaf(root)[-1][2])

for attempt in range(3):
    try:
        r=read_header();config=r['Spec']['Configuration'] or {}
        print(json.dumps({'runId':r['Id'],'kind':['Scan','Review','Backup','Modify','FullPipeline','ReadOnly','Preflight'][r['Spec']['Kind']],
            'state':['Running','Completed','Cancelled','Failed','Interrupted'][r['State']],
            'version':r['Device']['AppVersion'],'round':config.get('Round'),'attempted':r['Attempted'],
            'pending':r['Pending'],'success':r['Succeeded'],'restored':r['Restored'],'restoreFailed':r['RestoreFailed'],
            'processingSeconds':r['ElapsedMs']/1000},ensure_ascii=False));break
    except (ValueError,AssertionError,KeyError,IndexError,StopIteration):
        if attempt==2:raise SystemExit('Checkpoint observation unavailable; leave the current task running.')
        time.sleep(.2)
