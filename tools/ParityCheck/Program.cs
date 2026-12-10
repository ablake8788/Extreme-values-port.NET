using System.Globalization;
using System.Text.Json;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;

// Compares the C# loader and engine with reference results written by the Python app
// (make_reference.py): same readings, same numbers (relative tolerance 1e-9), same flags and states.
// Usage: ParityCheck <reference folder> <python app folder>
if (args.Length > 0 && args[0] == "insights") return InsightsCheck.Run(args[1..]);
var refDir = args.Length > 0 ? args[0] : "reference";
var pyDir = args.Length > 1 ? args[1] : ".";
var inv = CultureInfo.InvariantCulture;
var files = new Dictionary<string, string>
{
    ["small"] = "uploads/7b7b51de366e4e58bd3d29c7d24c93e1.csv",
    ["csv"] = "uploads/0b70891f1a544daf8e20ed9cafcea3e1.csv",
    ["xlsx"] = "uploads/5ddbb0bb95924d06a7bd9c9a2c0f398b.xlsx",
    ["sites"] = "converted/2_sensors_La-Z-Boy_last_4_months_converted.xlsx",
};
int failures = 0, checks = 0;
var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(refDir, "manifest.json"))).RootElement;

foreach (var (key, rel) in files)
{
    if (!File.Exists(Path.Combine(refDir, $"{key}_series.csv")) || !File.Exists(Path.Combine(pyDir, rel)))
    {
        Console.WriteLine($"skip {key}: no reference (run tools/make_reference.py) or no data file");
        continue;
    }
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var df = DataLoader.ReadTable(Path.Combine(pyDir, rel));
    var fileMeta = manifest.EnumerateArray().First(e => e.TryGetProperty("file", out var f) && f.GetProperty("key").GetString() == key).GetProperty("file");
    var pyCols = fileMeta.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
    Check($"{key}: columns", pyCols.SequenceEqual(DataLoader.ColumnNames(df)),
          $"py={string.Join("|", pyCols)} cs={string.Join("|", DataLoader.ColumnNames(df))}");
    Check($"{key}: rows", fileMeta.GetProperty("rows").GetInt32() == df.RowCount, $"py={fileMeta.GetProperty("rows")} cs={df.RowCount}");
    var pyGroups = JsonSerializer.Serialize(fileMeta.GetProperty("groups"));
    var csGroups = JsonSerializer.Serialize(DataLoader.GroupValues(df));
    Check($"{key}: group values", pyGroups == csGroups, $"\n py={pyGroups[..Math.Min(300, pyGroups.Length)]}\n cs={csGroups[..Math.Min(300, csGroups.Length)]}");
    // "All sites": every sensor / site analysed on its own (as make_reference.py)
    Dictionary<string, string?>? filters = key switch
    {
        "xlsx" => new() { ["SensorID"] = DataLoader.All },
        "sites" => new() { ["Site"] = DataLoader.All },
        _ => null,
    };
    var s = DataLoader.ExtractSeries(df, null, fileMeta.GetProperty("value_column").GetString()!, filters: filters);
    var refSeries = ReadCsv(Path.Combine(refDir, $"{key}_series.csv"));
    Check($"{key}: series length", refSeries.Count == s.Values.Length, $"py={refSeries.Count} cs={s.Values.Length}");
    int bad = 0;
    for (int i = 0; i < Math.Min(refSeries.Count, s.Values.Length); i++)
    {
        if (refSeries[i]["Timestamp"] != s.Timestamps.Text(i) || !Same(refSeries[i]["Value"], s.Values[i]))
        {
            if (bad++ < 3) Console.WriteLine($"   row {i}: py {refSeries[i]["Timestamp"]} {refSeries[i]["Value"]} | cs {s.Timestamps.Text(i)} {s.Values[i]}");
        }
    }
    Check($"{key}: series timestamps + values", bad == 0, $"{bad} rows differ");
    var pyBlocks = fileMeta.GetProperty("series_groups").EnumerateArray().Select(g => g.GetString()).ToList();
    var csBlocks = (s.Groups ?? []).Distinct().Order(StringComparer.Ordinal).ToList();
    Check($"{key}: 'All sites' groups", pyBlocks.SequenceEqual(csBlocks), $"py={string.Join("|", pyBlocks)} cs={string.Join("|", csBlocks)}");
    Console.WriteLine($"   read + extract {sw.ElapsedMilliseconds} ms");

    foreach (var method in ExtremeParams.Methods)
    {
        var refPath = Path.Combine(refDir, $"{key}_{method}.csv");
        if (!File.Exists(refPath)) continue;
        sw.Restart();
        var ep = new ExtremeParams { BaselineMethod = method, MaxGapMinutes = 30 };
        var r = ExtremeChangeEngine.RunGroupedAnalysis(s.Timestamps, s.Values, s.Groups, ep, new ChangeParams(), new MaterialityWeights(), s.GapTimes);
        long ms = sw.ElapsedMilliseconds;
        var py = ReadCsv(refPath);
        Check($"{key}/{method}: rows", py.Count == r.Table.Count, $"py={py.Count} cs={r.Table.Count}");
        var diffs = new Dictionary<string, int>();
        string? example = null;
        for (int i = 0; i < Math.Min(py.Count, r.Table.Count); i++)
            foreach (var col in AnalysisTable.ColumnOrder)
            {
                if (!py[i].TryGetValue(col, out var pv)) continue;
                var cv = r.Table.Cell(col, i);
                if (!Equal(pv, cv))
                {
                    diffs[col] = diffs.GetValueOrDefault(col) + 1;
                    example ??= $"row {i} {col}: py='{pv}' cs='{cv}'";
                }
            }
        Check($"{key}/{method}: every cell ({ms} ms)", diffs.Count == 0,
              string.Join(", ", diffs.Select(d => $"{d.Key}:{d.Value}")) + " | " + example);
        var summary = manifest.EnumerateArray().First(e => e.TryGetProperty("method", out var m) && m.GetString() == method
                                                            && e.GetProperty("key").GetString() == key);
        if (summary.TryGetProperty("summary", out var ps))
        {
            var cs = JsonSerializer.SerializeToElement(r.Summary);
            foreach (var k in new[] { "row_count", "extreme_periods", "persistent_periods", "confirmed_shift_periods",
                                      "material_extreme_periods", "abnormal_change_periods", "material_change_periods",
                                      "skipped_readings", "max_gap_note" })
                Check($"{key}/{method}: summary.{k}", ps.GetProperty(k).ToString() == cs.GetProperty(k).ToString(),
                      $"py={ps.GetProperty(k)} cs={cs.GetProperty(k)}");
        }
    }
}
// ---- report facts (what Ask AI and the AI report read), compared value by value
foreach (var key in new[] { "csv", "xlsx" })
{
    var fpath = Path.Combine(refDir, $"{key}_facts.json");
    if (!File.Exists(fpath) || !File.Exists(Path.Combine(pyDir, files[key]))) continue;
    var df = DataLoader.ReadTable(Path.Combine(pyDir, files[key]));
    var s = DataLoader.ExtractSeries(df, null, df.Columns[1].Name);
    var r = ExtremeChangeEngine.RunAnalysis(s.Timestamps, s.Values, new ExtremeParams(), new ChangeParams(), new MaterialityWeights(), s.GapTimes);
    var refName = s.Extras.Keys.FirstOrDefault(DataLoader.IsReferenceName);
    if (refName is not null)
    {
        var vals = s.Extras[refName].Where((_, i) => r.Keep[i]).Select(x => x is null ? (double?)null : Convert.ToDouble(x, inv)).ToList();
        r.Table.Reference = new ReferenceSeries(refName, vals);
    }
    var facts = TitaniumAnalytics.Core.Facts.ResultsFacts.Compute(r.Table, null, "AHU 1", "°F", "x");
    var cs = JsonSerializer.SerializeToElement(facts);
    var py = JsonDocument.Parse(File.ReadAllText(fpath)).RootElement;
    var diffs = new List<string>();
    JsonCompare.CompareJson(py, cs, "facts", diffs);
    // steps of the same size come out in an arbitrary order in pandas (unstable sort): compare sizes only
    diffs.RemoveAll(d => d.StartsWith("facts.changes.largest_steps[") && !d.Contains(".change:"));
    diffs.RemoveAll(d => d.StartsWith("facts.changes.largest_steps[") && d.Contains(".change:")
                         && d.Split(' ') is var parts && Math.Abs(double.Parse(parts[1][3..], inv)) == Math.Abs(double.Parse(parts[2][3..], inv)));
    Check($"{key}: report facts ({JsonCompare.CountLeaves(py)} values)", diffs.Count == 0, string.Join("\n      ", diffs.Take(15)));
}

Console.WriteLine($"\n{checks - failures} of {checks} checks passed.");
return failures == 0 ? 0 : 1;

void Check(string name, bool ok, string detail)
{
    checks++;
    if (!ok) { failures++; Console.WriteLine($"FAIL {name}: {detail}"); }
    else Console.WriteLine($"ok   {name}");
}

bool Same(string py, double cs) => double.TryParse(py, NumberStyles.Float, inv, out var p) && Close(p, cs);

bool Close(double a, double b) =>
    (double.IsNaN(a) && double.IsNaN(b)) || a == b || Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

bool Equal(string py, object? cs)
{
    if (cs is null) return py == "" || py == "nan" || py == "NaN" || py == "inf" || py == "-inf";
    if (cs is bool b) return py == (b ? "True" : "False");
    if (cs is string s) return py == s;
    double v = Convert.ToDouble(cs, inv);
    return double.TryParse(py, NumberStyles.Float, inv, out var p) && Close(p, v);
}

static List<Dictionary<string, string>> ReadCsv(string path)
{
    var lines = File.ReadAllLines(path);
    var header = Split(lines[0]);
    return lines.Skip(1).Select(l => { var f = Split(l); return header.Select((h, i) => (h, i < f.Count ? f[i] : "")).GroupBy(x => x.h).ToDictionary(g => g.Key, g => g.Last().Item2); }).ToList();
}

static List<string> Split(string line)
{
    var res = new List<string>(); var sb = new System.Text.StringBuilder(); bool q = false;
    for (int i = 0; i < line.Length; i++)
    {
        char c = line[i];
        if (q) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(c); }
        else if (c == '"') q = true;
        else if (c == ',') { res.Add(sb.ToString()); sb.Clear(); }
        else sb.Append(c);
    }
    res.Add(sb.ToString());
    return res;
}
