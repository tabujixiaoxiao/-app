"""Start/observe the debug-only, grant-restricted acceptance suite without restarting live work."""
import argparse
import json
import pathlib
import time
from device_common import Device

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--serial")
parser.add_argument("--adb")
parser.add_argument("--start", action="store_true")
parser.add_argument("--cancel", action="store_true")
parser.add_argument("--output", default="artifacts/performance-validation/device-reports")
args = parser.parse_args()
device = Device(args.serial, args.adb)
activity = "com.phototime.app/crc6454fe3334c10aa3ac.MainActivity"


def summary():
    result = device.private("files/performance-validation/summary.json")
    return json.loads(result.stdout) if result.returncode == 0 else None


if args.cancel:
    device.run("shell", "am", "start", "-n", activity, "--ez", "phototime_perf_cancel", "true")
    print("Cancellation requested; wait for current commit and restoration. Do not force-stop the app.")

current = summary()
if args.start:
    if current and current.get("State") == "Running":
        print("Attaching to existing acceptance; no restart or configuration overwrite.")
    else:
        cases = [{"Mode": "stress", "Count": 100, "Rounds": 1, "Concurrency": n, "ReadOnly": True}
                 for n in (1, 2, 4)]
        cases += [{"Mode": "stress", "Count": 100, "Rounds": 3},
                  {"Mode": "ab", "Count": 100, "Rounds": 3},
                  {"Mode": "stress", "Count": 1000, "Rounds": 3}]
        output = pathlib.Path(args.output).resolve()
        output.mkdir(parents=True, exist_ok=True)
        config = output / "cases.json"
        config.write_text(json.dumps(cases, indent=2), encoding="utf-8")
        device.run("push", str(config), "/data/local/tmp/phototime-perf-cases.json")
        device.run("shell", "run-as", "com.phototime.app", "mkdir", "-p", "files/performance-validation")
        device.run("shell", "run-as", "com.phototime.app", "cp", "/data/local/tmp/phototime-perf-cases.json",
                   "files/performance-validation/cases.json")
        previous = current.get("AcceptanceId") if current else None
        device.run("shell", "am", "start", "-n", activity, "--ez", "phototime_perf_selftest", "true")
        for _ in range(30):
            current = summary()
            if current and current.get("AcceptanceId") != previous:
                break
            time.sleep(1)
        else:
            raise SystemExit("No new acceptance acknowledgement; inspect app, do not blindly restart.")

while True:
    try:
        transport = device.run("get-state", check=False)
        if transport.returncode != 0 or transport.stdout.strip() != b"device":
            print("Device observation unavailable; waiting without restarting app.", flush=True)
            time.sleep(20)
            continue
        current = summary()
        if not current:
            raise SystemExit("No acceptance state. Install debug APK, grant fixtures and use --start.")
        pid = device.run("shell", "pidof", "com.phototime.app", check=False).stdout.strip()
        print(json.dumps({"state": current["State"], "completedEntries": len(current["Results"])}), flush=True)
        if current["State"] in ("Completed", "Failed", "Cancelled"):
            output = pathlib.Path(args.output).resolve()
            output.mkdir(parents=True, exist_ok=True)
            (output / "device-suite-summary.json").write_text(json.dumps(current, indent=2), encoding="utf-8")
            device.receive_reports(output)
            raise SystemExit(0 if current["State"] == "Completed" else 1)
        if not pid:
            raise SystemExit("App is not running; interrupted records need review, not automatic replay.")
    except (ValueError, OSError) as error:
        print("Observation unavailable, retrying without restarting: " + type(error).__name__, flush=True)
    time.sleep(20)
