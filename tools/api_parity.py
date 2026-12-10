"""API parity check: sends the same requests to the Python (Flask) app and the .NET app and
compares the JSON answers field by field (numbers with a relative tolerance of 1e-9).

    python tools/api_parity.py http://127.0.0.1:5101 http://127.0.0.1:5100 <data files...>
"""
import json
import math
import sys
import urllib.request
import uuid

PY, NET = sys.argv[1], sys.argv[2]
FILES = sys.argv[3:]


def call(base, path, data=None, file=None):
    if file:
        boundary = uuid.uuid4().hex
        name = file.split("/")[-1]
        body = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\n"
                f"Content-Type: application/octet-stream\r\n\r\n").encode() + open(file, "rb").read() + f"\r\n--{boundary}--\r\n".encode()
        req = urllib.request.Request(base + path, body, {"Content-Type": f"multipart/form-data; boundary={boundary}"})
    elif data is not None:
        req = urllib.request.Request(base + path, json.dumps(data).encode(), {"Content-Type": "application/json"})
    else:
        req = urllib.request.Request(base + path)
    try:
        with urllib.request.urlopen(req, timeout=600) as r:
            return r.status, json.loads(r.read().decode().replace("NaN", "null").replace("-Infinity", "null").replace("Infinity", "null"))
    except urllib.error.HTTPError as e:
        return e.code, json.loads(e.read().decode() or "{}")


def same(a, b, path, diffs, ignore=()):
    if any(path.endswith(i) or i in path for i in ignore):
        return
    if isinstance(a, bool) or isinstance(b, bool):
        if a != b:
            diffs.append(f"{path}: py={a!r} net={b!r}")
    elif isinstance(a, (int, float)) and isinstance(b, (int, float)):
        if not (a == b or abs(a - b) <= 1e-9 * max(1, abs(a), abs(b))):
            diffs.append(f"{path}: py={a!r} net={b!r}")
    elif isinstance(a, dict) and isinstance(b, dict):
        for k in a:
            if k in b:
                same(a[k], b[k], f"{path}.{k}", diffs, ignore)
            else:
                diffs.append(f"{path}.{k}: missing in .NET")
        for k in b:
            if k not in a:
                diffs.append(f"{path}.{k}: extra in .NET")
    elif isinstance(a, list) and isinstance(b, list):
        if len(a) != len(b):
            diffs.append(f"{path}: {len(a)} items in py, {len(b)} in .NET")
        for i, (x, y) in enumerate(zip(a, b)):
            same(x, y, f"{path}[{i}]", diffs, ignore)
            if len(diffs) > 40:
                return
    elif a != b:
        diffs.append(f"{path}: py={a!r} net={b!r}")


ok = fail = 0


def check(name, a, b, ignore=()):
    global ok, fail
    diffs = []
    same(a, b, "", diffs, ignore)
    if diffs:
        fail += 1
        print(f"FAIL {name}:\n   " + "\n   ".join(diffs[:12]))
    else:
        ok += 1
        print(f"ok   {name}")


for f in FILES:
    s1, up_py = call(PY, "/api/upload", file=f)
    s2, up_net = call(NET, "/api/upload", file=f)
    check(f"{f}: upload", up_py, up_net, ignore=(".token",))
    tp, tn = up_py["token"], up_net["token"]
    vcol = up_py["columns"][1]
    q = f"?token={{}}&sheet=&timestamp_column="
    check(f"{f}: time_range", call(PY, "/api/time_range" + q.format(tp))[1], call(NET, "/api/time_range" + q.format(tn))[1])
    groups = [g["column"] for g in up_py.get("groups") or [] if len(g["values"]) > 1]
    filters_list = [None] + ([{groups[0]: "__all__"}] if groups else []) + \
                   ([{groups[0]: up_py["groups"][[g["column"] for g in up_py["groups"]].index(groups[0])]["values"][0]["value"]}] if groups else [])
    for filters in filters_list:
        for method in ("bollinger", "ewma", "percentile", "iqr", "mad", "sametime"):
            payload = {"value_column": vcol, "baseline_method": method, "window": 20, "k_e": 2.0, "max_gap_minutes": "30"}
            if filters:
                payload["filters"] = filters
            a = call(PY, "/api/analyze", dict(payload, token=tp))
            b = call(NET, "/api/analyze", dict(payload, token=tn))
            check(f"{f} {filters or ''} {method}: analyze (HTTP {a[0]}/{b[0]}, {len(a[1].get('rows') or [])} rows)", a[1], b[1],
                  ignore=(".large.result_id",))
    # a period and bad input
    payload = {"token": None, "value_column": vcol, "date_from": "2025-11-02T00:00", "date_to": "2025-11-20T23:59"}
    check(f"{f}: analyze with a period", call(PY, "/api/analyze", dict(payload, token=tp))[1], call(NET, "/api/analyze", dict(payload, token=tn))[1])
    check(f"{f}: unknown column", call(PY, "/api/analyze", {"token": tp, "value_column": "nope"}),
          call(NET, "/api/analyze", {"token": tn, "value_column": "nope"}))
check("unknown upload", call(PY, "/api/analyze", {"token": "abc.csv", "value_column": "x"}),
      call(NET, "/api/analyze", {"token": "abc.csv", "value_column": "x"}))
print(f"\n{ok} of {ok + fail} API checks passed.")
sys.exit(1 if fail else 0)
