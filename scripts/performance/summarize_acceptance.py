"""Audit the full device matrix and summarize measured, build-specific results."""
import argparse
import json
import pathlib
import statistics

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("directory", type=pathlib.Path)
args = parser.parse_args()
summary = json.loads((args.directory / "device-suite-summary.json").read_text(encoding="utf-8"))
assert summary["State"] == "Completed", "Device acceptance has not completed"
assert all(row.get("Success") for row in summary["Results"])
reports = [json.loads(p.read_text(encoding="utf-8")) for p in args.directory.rglob("PhotoTime-performance-*.json")]
by_id = {r["Run"]["Id"]: r for r in reports}
formal = []
for row in summary["Results"]:
    if row["Mode"] != "stress":
        continue
    assert len(row["Ids"]) == row["Rounds"]
    for id_ in row["Ids"]:
        report = by_id[id_]
        run = report["Run"]
        assert run["State"] == "Completed" and not run["Incomplete"]
        assert run["DroppedSamples"] == 0 and run["Succeeded"] == row["Count"]
        assert run["Failed"] == 0 and run["RestoreFailed"] == 0
        if not row["ReadOnly"]:
            assert run["Restored"] == row["Count"]
        formal.append({"kind": run["Spec"]["Kind"], "count": row["Count"],
                       "round": run["Spec"]["Configuration"]["Round"],
                       "requestedConcurrency": run["Spec"]["Configuration"]["RequestedConcurrency"],
                       "actualReadPeak": run["ActualReadPeak"], "processingSeconds": run["ElapsedMs"] / 1000,
                       "throughput": report["Throughput"], "p95Ms": report["Latency"]["P95Ms"],
                       "sampledPeakPssMiB": report["PeakPssBytes"] / 1048576,
                       "restored": run["Restored"]})
ab = [r for r in summary["Results"] if r["Mode"] == "ab"]
off = [r["ElapsedMs"] for r in ab if not r["Monitoring"]]
on = [r["ElapsedMs"] for r in ab if r["Monitoring"]]
assert len(on) == len(off) == 3 and all(r["Restored"] == r["Count"] for r in ab)
overhead = (statistics.median(on) / statistics.median(off) - 1) * 100
output = {"acceptanceId": summary["AcceptanceId"], "state": "Completed",
          "buildFingerprints": sorted({r["Run"]["Device"]["BuildFingerprint"] for r in reports}),
          "formalRuns": formal, "monitorOffMedianMs": statistics.median(off),
          "monitorOnMedianMs": statistics.median(on), "processingOverheadPercent": overhead,
          "overheadTarget3PercentPassed": overhead <= 3,
          "scope": "Same build/device/fixture; processing phase includes monitor startup, excludes later restore/export. Values are not a speed guarantee for other photos or devices."}
(args.directory / "acceptance-summary.json").write_text(json.dumps(output, indent=2), encoding="utf-8")
print(json.dumps(output, indent=2))
