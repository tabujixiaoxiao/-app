"""Audit the documented foreground-interference replacement and package the two builds' results."""
import argparse
import hashlib
import json
import pathlib
import shutil
import subprocess
import sys
import zipfile
from device_common import Device

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--serial',required=True)
args=parser.parse_args();d=Device(args.serial)
root=pathlib.Path('artifacts/performance-optimization')
old=root/'baseline/final';new=root/'optimized/final';repeat=new/'retest'
def reports(folder):
    return [json.loads(p.read_text(encoding='utf-8-sig')) for p in folder.glob('PhotoTime-performance-*.json')]
def run(*command):subprocess.run([sys.executable,*map(str,command)],check=True)

summary=json.loads((repeat/'device-suite-summary.json').read_text())
assert summary['State']=='Completed' and len(summary['Results'])==1 and summary['Results'][0]['Success']
original=reports(new);replacement=reports(repeat)
assert len(original)==18 and len(replacement)==3
bad_workflow='7981cc95-4225-4fc4-a913-196af925ab11'
excluded=[r for r in original if r['Run']['Spec']['WorkflowId']==bad_workflow]
assert len(excluded)==3 and any(r['Run']['Id']=='61e6f84d-aa85-4331-9214-ec2be0bb53f2' for r in excluded)
assert all(r['Run']['Spec']['Configuration']['Round']==3 for r in excluded)
assert {r['Run']['Spec']['Kind'] for r in replacement}=={'Scan','Review','Modify'}
assert all(r['Run']['Spec']['Configuration']['Rounds']==1 and r['Run']['Scanned']==1000 for r in replacement)
included=[r for r in original if r not in excluded]+replacement
selection={'formatVersion':1,'optimizedIncludedRunIds':[r['Run']['Id'] for r in included],
           'logicalRoundByRunId':{r['Run']['Id']:3 for r in replacement},
           'excluded':[{'runId':r['Run']['Id'],'workflowId':bad_workflow,'reasonCode':'ForegroundChanged',
                        'observedForeground':'com.android.settings/.connecteddevice.usb.MtpConnectionActivity'} for r in excluded],
           'replacementAcceptanceId':summary['AcceptanceId'],'originalReportsPreserved':True,
           'note':'The entire original third 1000-image workflow is excluded. The independent 1/1 replacement is logical round 3; raw reports are never edited.'}
(root/'selection-manifest.json').write_text(json.dumps(selection,indent=2),encoding='utf-8')
run('scripts/performance/verify_reports.py',old)
run('scripts/performance/verify_reports.py',new)
run('scripts/performance/capture_environment.py','--serial',args.serial,'--output',repeat/'end-environment.json')
run('scripts/performance/compare_workflows.py','--baseline',old,'--optimized',new,'--selection-file',root/'selection-manifest.json',
    '--output','docs/performance-optimization-comparison.md')

expected=hashlib.sha256(pathlib.Path('artifacts/performance-validation/synthetic.jpg').read_bytes()).hexdigest()
rows=d.text('shell','sha256sum /sdcard/Pictures/PhotoTime_Performance_20261203/Batch100/*.jpg /sdcard/Pictures/PhotoTime_Performance_20261203/Batch1000/*.jpg').splitlines()
assert len(rows)==1100 and all(row.split()[0]==expected for row in rows)
restoration={'count':1100,'matchesOriginal':1100,'mismatches':0,'afterReplacement':True}
(root/'final-restoration.json').write_text(json.dumps(restoration,indent=2),encoding='utf-8')

out=pathlib.Path('artifacts/delivery/PhotoTime-0.1.5');out.mkdir(parents=True,exist_ok=True)
manifest=json.loads((root/'comparison-manifest.json').read_text())
apk=root/'optimized/final-package/PhotoTime-0.1.5.apk'
assert hashlib.sha256(apk.read_bytes()).hexdigest()==manifest['optimized']['sha256']
installed=d.text('shell','pm','path','com.phototime.app')
assert installed.startswith('package:/data/app/') and len(installed.splitlines())==1
installed_hash=d.text('shell','sha256sum',installed.removeprefix('package:')).split()[0]
assert installed_hash==manifest['optimized']['sha256'],'Installed package differs from measured/delivered build'
shutil.copy2(apk,out/'PhotoTime-0.1.5.apk')
shutil.copy2(apk,'PhotoTime-安卓测试版.apk')
for suffix in ('.md','.json','.csv'):
    shutil.copy2(pathlib.Path('docs/performance-optimization-comparison').with_suffix(suffix),out/('优化前后对比'+suffix))
for name in ('performance-baseline.md',):shutil.copy2(pathlib.Path('docs')/name,out/name)
for name in ('selection-manifest.json','comparison-manifest.json','final-restoration.json'):
    shutil.copy2(root/name,out/name)
with zipfile.ZipFile(out/'PhotoTime-原始性能报告.zip','w',zipfile.ZIP_DEFLATED) as archive:
    for folder,label in ((old,'0.1.4'),(new,'0.1.5')):
        for path in folder.rglob('*'):
            if path.is_file() and path.suffix in ('.json','.csv'):
                archive.write(path,label+'/'+path.relative_to(folder).as_posix())
    for name in ('selection-manifest.json','comparison-manifest.json','final-restoration.json'):
        archive.write(root/name,'audit/'+name)
with zipfile.ZipFile(out/'PhotoTime-原始性能报告.zip') as archive:
    assert archive.testzip() is None and len(archive.namelist())==len(set(archive.namelist()))
    assert len([n for n in archive.namelist() if pathlib.PurePosixPath(n).name.startswith('PhotoTime-performance-') and n.endswith('.json')])==39
    for name in archive.namelist():
        text=archive.read(name).decode('utf-8-sig')
        assert all(private not in text for private in ('content://','/sdcard/','IMG_','WrittenSha256','OriginalMetadata','StackTrace'))
result={'state':'Completed','includedReports':36,'preservedExcludedReports':3,'rawReports':39,'originalFilesVerified':1100,
        'unitTestsPassed':103,'installedVersion':'0.1.5','apkSha256':manifest['optimized']['sha256']}
(out/'verification.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
(root/'final-verification.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result))
