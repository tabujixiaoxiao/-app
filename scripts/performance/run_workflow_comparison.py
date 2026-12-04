"""Observe an explicit three-phase synthetic-copy comparison; never resets photos or backups."""
import argparse
import io
import json
import pathlib
import tarfile
import time
import uuid
from device_common import Device

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--serial')
parser.add_argument('--adb')
parser.add_argument('--count',type=int,choices=(100,1000),default=100)
parser.add_argument('--rounds',type=int,choices=(1,2,3),default=3)
parser.add_argument('--both-counts',action='store_true',help='Run 100 then 1000 using the same installed build.')
parser.add_argument('--start',action='store_true')
parser.add_argument('--output',type=pathlib.Path,required=True)
args=parser.parse_args()
d=Device(args.serial,args.adb)
activity='com.phototime.app/crc6454fe3334c10aa3ac.MainActivity'
args.output.mkdir(parents=True,exist_ok=True)

def summary():
    result=d.private('files/performance-validation/summary.json')
    return json.loads(result.stdout) if result.returncode==0 else None

current=summary()
if args.start:
    if current and current['State']=='Running':
        raise SystemExit('Existing suite is Running; inspect its process/checkpoints before explicitly starting another.')
    config=[{'Mode':'workflow','Count':n,'Rounds':args.rounds} for n in ((100,1000) if args.both_counts else (args.count,))]
    path=args.output/'cases.json';path.write_text(json.dumps(config,indent=2),encoding='utf-8')
    d.run('push',str(path.resolve()),'/data/local/tmp/phototime-perf-cases.json')
    d.run('shell','run-as','com.phototime.app','cp','/data/local/tmp/phototime-perf-cases.json','files/performance-validation/cases.json')
    previous=current['AcceptanceId'] if current else None
    d.run('shell','am','start','-n',activity,'--ez','phototime_perf_selftest','true')
    for _ in range(30):
        current=summary()
        if current and current['AcceptanceId']!=previous:break
        time.sleep(1)
    else:raise SystemExit('No acknowledgement; do not blindly restart.')

acceptance=current['AcceptanceId'] if current else None
while True:
    try:
        if d.run('get-state',check=False).stdout.strip()!=b'device':
            print('Waiting for device without restarting test.',flush=True);time.sleep(10);continue
        current=summary()
        if not current or current['AcceptanceId']!=acceptance:raise SystemExit('Suite identity changed; inspect before continuing.')
        print(json.dumps({'acceptance':acceptance,'state':current['State'],'entries':len(current['Results'])}),flush=True)
        if current['State']!='Running':
            (args.output/'device-suite-summary.json').write_text(json.dumps(current,indent=2),encoding='utf-8')
            ids=[str(uuid.UUID(id)) for entry in current['Results'] for id in entry.get('Ids',[])]
            if ids:
                paths=[p for id in ids for p in ('PhotoTime-performance-'+id+'.json',id)]
                data=d.run('exec-out','run-as','com.phototime.app','tar','-cf','-','-C','files/performance-validation/exports',*paths).stdout
                root=args.output.resolve()
                with tarfile.open(fileobj=io.BytesIO(data)) as archive:
                    for member in archive.getmembers():
                        if not member.isfile():continue
                        target=(root/member.name).resolve()
                        if not target.is_relative_to(root):raise ValueError('Unsafe report archive')
                        target.parent.mkdir(parents=True,exist_ok=True)
                        target.write_bytes(archive.extractfile(member).read())
            raise SystemExit(0 if current['State']=='Completed' else 1)
        if not d.run('shell','pidof','com.phototime.app',check=False).stdout.strip():
            raise SystemExit('App process ended; keep backups and review interrupted records. No automatic replay.')
    except (OSError,ValueError) as error:
        print('Observation unavailable: '+type(error).__name__+'; retrying without restart.',flush=True)
    time.sleep(10)
