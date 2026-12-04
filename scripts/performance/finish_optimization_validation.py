"""Attach to the known reference suite, then test the frozen optimized APK.

No test dataset reset, backup deletion, quota change or automatic interrupted-job replay.
"""
import argparse
import hashlib
import json
import pathlib
import subprocess
import sys
import time
from device_common import Device

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--serial',required=True)
parser.add_argument('--baseline-acceptance',required=True)
parser.add_argument('--optimized-apk',type=pathlib.Path,required=True)
args=parser.parse_args();d=Device(args.serial)
root=pathlib.Path('artifacts/performance-optimization')
state={'formatVersion':1,'state':'Running','phase':'reference','baselineAcceptance':args.baseline_acceptance}

def save():
    path=root/'pipeline-state.json';tmp=path.with_suffix('.tmp')
    tmp.write_text(json.dumps(state,indent=2),encoding='utf-8');tmp.replace(path)

def run(*command):
    subprocess.run([sys.executable,*map(str,command)],check=True)

def observe(output,start=False):
    command=[sys.executable,'scripts/performance/run_workflow_comparison.py','--serial',args.serial,'--output',str(output)]
    if start:command+=['--start','--both-counts','--rounds','3']
    child=subprocess.Popen(command)
    state['observerPid']=child.pid;save()
    last=0
    while child.poll() is None:
        if time.monotonic()-last>=60:
            last=time.monotonic()
            result=subprocess.run([sys.executable,'scripts/performance/peek_device_progress.py','--serial',args.serial],capture_output=True,text=True,encoding='utf-8')
            if result.returncode==0:
                try:
                    progress=json.loads(result.stdout);state['progress']=progress;save()
                    print(json.dumps({'progress':progress},ensure_ascii=False),flush=True)
                except json.JSONDecodeError:pass
            power=d.run('shell','dumpsys','power',check=False).stdout.decode('utf-8','replace')
            if 'mWakefulness=Asleep' in power:
                state['conditionsWarning']='Screen sleep observed; inspect comparability before accepting results.';save()
        time.sleep(2)
    if child.returncode:raise RuntimeError('Observer/test did not complete successfully; no automatic restart or reinstall.')

def verify_originals(label):
    expected=hashlib.sha256(pathlib.Path('artifacts/performance-validation/synthetic.jpg').read_bytes()).hexdigest()
    rows=d.text('shell','sha256sum /sdcard/Pictures/PhotoTime_Performance_20261203/Batch100/*.jpg /sdcard/Pictures/PhotoTime_Performance_20261203/Batch1000/*.jpg').splitlines()
    assert len(rows)==1100 and all(row.split()[0]==expected for row in rows),'Synthetic copies were not fully restored'
    (root/(label+'-restoration.json')).write_text(json.dumps({'count':1100,'matchesOriginal':1100,'mismatches':0}),encoding='utf-8')

try:
    current=json.loads(d.private('files/performance-validation/summary.json').stdout)
    assert current['AcceptanceId']==args.baseline_acceptance,'Different native suite; inspect without restarting'
    assert current['State'] in ('Running','Completed'),'Reference suite was interrupted/failed'
    save();observe(root/'baseline/final')
    verify_originals('reference')
    run('scripts/performance/verify_reports.py',root/'baseline/final')
    run('scripts/performance/capture_environment.py','--serial',args.serial,'--output',root/'baseline/final/end-environment.json')
    manifest=json.loads((root/'comparison-manifest.json').read_text())
    assert hashlib.sha256(args.optimized_apk.read_bytes()).hexdigest()==manifest['optimized']['sha256']
    state['phase']='install-optimized';save()
    print(d.text('install','-r',str(args.optimized_apk.resolve())),flush=True)
    d.run('shell','input','keyevent','224')
    d.run('shell','input','keyevent','82')
    state['phase']='optimized';save()
    observe(root/'optimized/final',start=True)
    verify_originals('optimized')
    run('scripts/performance/verify_reports.py',root/'optimized/final')
    run('scripts/performance/capture_environment.py','--serial',args.serial,'--output',root/'optimized/final/end-environment.json')
    state['phase']='comparison';save()
    run('scripts/performance/compare_workflows.py','--baseline',root/'baseline/final','--optimized',root/'optimized/final',
        '--output','docs/performance-optimization-comparison.md')
    state['phase']='finished';state['state']='Completed';save()
    print('Both frozen builds completed all three phases, both counts and all three rounds; original bytes verified.',flush=True)
except Exception as error:
    state['state']='Failed';state['failureCategory']=type(error).__name__;save()
    raise
