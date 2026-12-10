"""Writes reference outputs of the Python engine for the C# parity check (tools/ParityCheck).

Run from the Python app folder with its own Python:
    cd ..\\working\\extreme_analytics_lab
    .venv\\Scripts\\python.exe "..\\..\\C#.Net8\\tools\\make_reference.py" "..\\..\\C#.Net8\\tools\\reference"
The sample files listed below are uploads in that folder; change them to any files you want to compare.
"""
import json, sys, os
sys.path.insert(0, os.getcwd())          # run from the Python app folder
import numpy as np, pandas as pd
from app.services import data_loader as dl
from app.services.extreme_change_engine import ExtremeParams, ChangeParams, MaterialityWeights, run_analysis, run_grouped_analysis

OUT = sys.argv[1]
os.makedirs(OUT, exist_ok=True)
files = {
    "small": "uploads/7b7b51de366e4e58bd3d29c7d24c93e1.csv",
    "csv": "uploads/0b70891f1a544daf8e20ed9cafcea3e1.csv",
    "xlsx": "uploads/5ddbb0bb95924d06a7bd9c9a2c0f398b.xlsx",
    "sites": "converted/2_sensors_La-Z-Boy_last_4_months_converted.xlsx",
}
manifest = []
for key, path in files.items():
    df = dl.read_table(path)
    meta = {"key": key, "path": path, "columns": dl.column_names(df), "rows": len(df),
            "groups": dl.group_values(df), "group_combos": dl.group_combos(df)}
    vcol = df.columns[1]
    meta["value_column"] = vcol
    # "All sites": every sensor / site analysed on its own
    filters_list = [{"xlsx": {"SensorID": dl.ALL}, "sites": {"Site": dl.ALL}}.get(key)]
    for filters in filters_list:
        ts, vs = dl.extract_series(df, None, vcol, filters=filters)
        groups = dl.last_series_groups()
        # Excel time fractions give times like 17:16:40.999999999 in pandas; the C# reader rounds
        # them to the millisecond (Excel's own precision). Compare on the same readings.
        if len(ts) and isinstance(ts[0], pd.Timestamp):
            ts = list(pd.DatetimeIndex(ts).round("ms"))
        m = dl.last_meta() or {}
        secs = m.get("utc_seconds")
        gap_times = pd.to_datetime(secs, unit="s", utc=True) if secs else None
        pd.DataFrame({"Timestamp": [str(t) for t in ts], "Value": vs,
                      "Group": groups if groups else [""] * len(vs),
                      "Utc": secs if secs else [np.nan] * len(vs)}).to_csv(f"{OUT}/{key}_series.csv", index=False)
        for method in ("bollinger", "ewma", "percentile", "iqr", "mad", "sametime"):
            ep = ExtremeParams(baseline_method=method, max_gap_minutes=30.0)
            try:
                if groups and len(set(groups)) > 1:
                    r = run_grouped_analysis(ts, vs, groups, ep, ChangeParams(), MaterialityWeights(), gap_times=gap_times)
                else:
                    r = run_analysis(ts, vs, ep, ChangeParams(), MaterialityWeights(), gap_times=gap_times)
            except Exception as exc:
                manifest.append({"key": key, "method": method, "error": str(exc)})
                continue
            t = r.table.loc[:, ~r.table.columns.duplicated()].copy()
            for c in ("Timestamp", "EventStartTime", "EventEndTime"):
                t[c] = [None if v is None or (not isinstance(v, str) and pd.isna(v)) else str(v) for v in t[c]]
            t.to_csv(f"{OUT}/{key}_{method}.csv", index=False, float_format="%.10g")
            s = {k: v for k, v in r.summary.items() if k != "groups"}
            manifest.append({"key": key, "method": method, "summary": s})
    meta["series_groups"] = sorted(set(groups)) if groups else []
    manifest.append({"file": meta})
import math
def clean(o):
    if isinstance(o, dict): return {k: clean(v) for k, v in o.items()}
    if isinstance(o, list): return [clean(v) for v in o]
    if isinstance(o, float) and not math.isfinite(o): return None
    return o
json.dump(clean(manifest), open(f"{OUT}/manifest.json", "w"), indent=1, default=str)
print("done", len(manifest))

# facts for the AI answers (as /api/ask builds them: the analysis table + outside temperature)
from app.services.results_facts import compute_facts
from app.routes.api import _with_outside
for key in ("csv", "xlsx"):
    df = dl.read_table(files[key])
    ts, vs = dl.extract_series(df, None, df.columns[1])
    ts = list(pd.DatetimeIndex(ts).round("ms"))
    m = dl.last_meta() or {}
    gap_times = pd.to_datetime(m["utc_seconds"], unit="s", utc=True) if m.get("utc_seconds") else None
    r = run_analysis(ts, vs, ExtremeParams(), ChangeParams(), MaterialityWeights(), gap_times=gap_times)
    ex = dl.last_extras() or {}
    ref = next((c for c in ex if dl.is_reference_name(c)), None)
    if ref:
        vals = [v for v, k in zip(ex[ref], r.keep) if k]
        r.table.attrs["reference"] = {"label": ref, "values": vals}
    f = compute_facts(_with_outside(r.table), location="AHU 1", units="°F", source_name="x")
    json.dump(clean(f), open(f"{OUT}/{key}_facts.json", "w"), indent=1, default=str)
print("facts done")
