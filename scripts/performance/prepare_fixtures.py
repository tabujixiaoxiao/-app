"""Generate deterministic synthetic JPEGs and copy into an owned test directory.
Requires Python >=3.10 and Pillow only on the development computer, never in the app.
"""
import argparse
import datetime
import json
import pathlib
import random
import PIL
from PIL import Image
from device_common import Device

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--serial")
parser.add_argument("--adb")
parser.add_argument("--reset", action="store_true", help="Replace only this generator's marked fixtures")
args = parser.parse_args()
device = Device(args.serial, args.adb)
remote = "/sdcard/Pictures/PhotoTime_Performance_20261203"
marker = remote + "/.phototime-synthetic-v1.json"
listing = device.run("shell", "ls", "-A", remote, check=False)
existing = listing.returncode == 0 and bool(listing.stdout.strip())
ownership = device.run("shell", "cat", marker, check=False)
if existing:
    try:
        owned = json.loads(ownership.stdout).get("Generator") == "PhotoTime.SyntheticFixture.v1"
    except (ValueError, AttributeError):
        owned = False
    if not owned or not args.reset:
        raise SystemExit("Existing directory is unmarked or --reset was not given; nothing changed.")

output = pathlib.Path(__file__).resolve().parents[2] / "artifacts/performance-validation"
output.mkdir(parents=True, exist_ok=True)
image = Image.frombytes("RGB", (1024, 768), random.Random(42).randbytes(1024 * 768 * 3))
exif = Image.Exif()
exif[0x8769] = {0x9003: "2020:01:02 03:04:05"}
fixture = output / "synthetic.jpg"
image.save(fixture, quality=94, exif=exif)
manifest = {"Generator": "PhotoTime.SyntheticFixture.v1", "Seed": 42, "Pillow": PIL.__version__,
            "Width": 1024, "Height": 768, "Quality": 94, "ImageBytes": fixture.stat().st_size,
            "Counts": [100, 1000]}
local_marker = output / "synthetic-fixture.json"
local_marker.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
device.run("push", str(fixture), "/data/local/tmp/phototime-perf-synthetic.jpg")
commands = ["TZ=Asia/Shanghai touch -t 202001020304.05 /data/local/tmp/phototime-perf-synthetic.jpg"]
for count in (100, 1000):
    folder = remote + "/Batch" + str(count)
    commands.append("mkdir -p " + folder)
    for i in range(count):
        name = (datetime.datetime(2023, 1, 1) + datetime.timedelta(seconds=i)).strftime("IMG_%Y%m%d_%H%M%S.jpg")
        commands.append("cp -p /data/local/tmp/phototime-perf-synthetic.jpg " + folder + "/" + name)
device.run("shell", "sh", input=("\n".join(commands) + "\n").encode())
device.run("push", str(local_marker), marker)
print(json.dumps(manifest, indent=2))
print("Prepared synthetic copies only. Grant each Batch folder using the app's system picker before acceptance.")
