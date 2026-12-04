"""Check exported JSON/CSV metrics and privacy independently of the C# aggregator."""
import argparse
import csv
import io
import json
import math
import pathlib

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("directory", type=pathlib.Path)
args = parser.parse_args()
checked = 0
for path in args.directory.rglob("PhotoTime-performance-*.json"):
    text = path.read_text(encoding="utf-8-sig")
    report = json.loads(text)
    assert report["FormatVersion"] == 1
    for private in ("content://", "file://", "/storage/", "/sdcard/", "IMG_", '"SourceId"',
                    '"SourceName"', '"OriginalMetadata"', '"WrittenSha256"', '"StackTrace"', '"RecoveryOperation"'):
        assert private not in text, (path.name, private)
    run = report["Run"]
    assert run["Attempted"] == run["Succeeded"] + run["Failed"] + run["Cancelled"]
    assert run["NotStarted"] == max(0, run["Pending"] - run["Attempted"])
    samples = sorted(item["ElapsedMs"] for item in report["Items"])
    assert len(samples) == report["Latency"]["Count"]
    for key, q in (("P50Ms", .50), ("P95Ms", .95), ("P99Ms", .99)):
        expected = samples[math.ceil(len(samples) * q) - 1] if samples else None
        assert report["Latency"][key] == expected, (path.name, key)
    if samples:
        assert math.isclose(report["Latency"]["MeanMs"], sum(samples) / len(samples), rel_tol=1e-12)
    if run["ElapsedMs"] > 0:
        count = run["Scanned"] if run["Spec"]["Kind"] == "Scan" else run["Attempted"]
        assert math.isclose(report["Throughput"], count * 1000 / run["ElapsedMs"], rel_tol=1e-12)
    if run["State"] == "Completed" and not run["Incomplete"]:
        assert len(samples) == run["Attempted"]
    checked += 1
for path in args.directory.rglob("*.csv"):
    assert path.read_bytes().startswith(b"\xef\xbb\xbf"), path
    text = path.read_text(encoding="utf-8-sig")
    rows = list(csv.reader(io.StringIO(text)))
    assert rows and all(len(row) == len(rows[0]) for row in rows)
    assert "content://" not in text and "/sdcard/" not in text and "IMG_" not in text
if checked == 0:
    raise SystemExit("No performance reports found.")
print(json.dumps({"reportsVerified": checked, "privacyChecks": "passed", "percentiles": "nearest-rank"}, indent=2))
