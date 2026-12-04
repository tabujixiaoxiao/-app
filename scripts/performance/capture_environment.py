"""Capture numeric benchmark conditions, outside timed phases; no source-photo access."""
import argparse
import datetime
import json
import pathlib
import re
from device_common import Device

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--serial')
parser.add_argument('--output',type=pathlib.Path,required=True)
args=parser.parse_args();d=Device(args.serial)
battery=d.text('shell','dumpsys','battery');power=d.text('shell','dumpsys','power')
def field(name):
    match=re.search(r'^\s*'+re.escape(name)+r':\s*(\S+)',battery,re.M)
    return match.group(1) if match else None
temperature=field('temperature')
wake=re.search(r'mWakefulness=(\w+)',power)
package=d.text('shell','dumpsys','package','com.phototime.app')
version=re.search(r'versionName=(\S+)',package)
usage=d.text('shell','run-as','com.phototime.app','du','-sk','files/backups').split()[0]
record={'formatVersion':1,'capturedUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),
        'appVersion':version.group(1) if version else None,'usbPowered':field('USB powered')=='true',
        'batteryPercent':int(field('level')),'temperatureC':int(temperature)/10 if temperature else None,
        'wakefulness':wake.group(1) if wake else None,'lowPower':d.text('shell','settings','get','global','low_power'),
        'backupAllocatedKiB':int(usage),'systemCacheCleared':False}
args.output.parent.mkdir(parents=True,exist_ok=True)
args.output.write_text(json.dumps(record,indent=2),encoding='utf-8')
print(json.dumps(record))
