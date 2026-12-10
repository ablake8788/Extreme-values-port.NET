using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Config;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Analysis;

/// <summary>
/// What the page sends to /api/analyze (and the report / ask / history routes): the upload token,
/// the sheet, the chosen columns, the period, the step 2 filters and every parameter.
/// Missing parameters fall back to the [defaults] in config.ini (Python: api.params_from).
/// </summary>
public sealed class AnalysisRequest
{
    public JsonObject Data { get; }
    public AnalysisRequest(JsonObject data) => Data = data;

    public string Token => Str("token") ?? "";
    public string? Sheet => Str("sheet") is { Length: > 0 } s ? s : null;
    public string? TimestampColumn => Str("timestamp_column") is { Length: > 0 } s ? s : null;
    public string ValueColumn => Str("value_column") ?? throw new KeyError("value_column");
    public string? DateFrom => Str("date_from") is { Length: > 0 } s ? s : null;
    public string? DateTo => Str("date_to") is { Length: > 0 } s ? s : null;

    public Dictionary<string, string?>? Filters =>
        Data["filters"] is JsonObject f ? f.ToDictionary(kv => kv.Key, kv => kv.Value is null ? null : NodeText(kv.Value)) : null;

    public string? Str(string key) => Data[key] is { } n ? NodeText(n) : null;

    static string NodeText(JsonNode n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : n.ToJsonString().Trim('"');

    double D(string key, double fallback) => Data[key] is { } n && double.TryParse(NodeText(n), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
        ? d : Data[key] is null ? fallback : throw new FormatException($"could not convert string to float: '{NodeText(Data[key]!)}'");

    int I(string key, int fallback)
    {
        if (Data[key] is not { } n) return fallback;
        string t = NodeText(n);
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        if (n is JsonValue v && v.GetValueKind() == JsonValueKind.Number) return (int)Math.Truncate(v.GetValue<double>());   // Python int(2.0)
        throw new FormatException($"invalid literal for int() with base 10: '{t}'");
    }

    /// <summary>Max time gap in minutes; blank or negative means off (0).</summary>
    double MaxGap(AnalysisDefaults d)
    {
        if (!Data.ContainsKey("max_gap_minutes")) return d.MAX_GAP_MINUTES;
        var n = Data["max_gap_minutes"];
        if (n is null || NodeText(n).Trim() == "") return 0;
        double v = double.Parse(NodeText(n), CultureInfo.InvariantCulture);
        return v > 0 ? v : 0;
    }

    public (ExtremeParams Ext, ChangeParams Chg, MaterialityWeights W) Params(AnalysisDefaults d)
    {
        string method = Str("baseline_method") ?? "bollinger";
        if (!ExtremeParams.Methods.Contains(method)) throw new ArgumentException($"Unknown baseline_method: {method}");
        var ep = new ExtremeParams
        {
            BaselineMethod = method, Window = I("window", d.WINDOW), EwmaAlpha = D("ewma_alpha", d.EWMA_ALPHA),
            KE = D("k_e", d.K_E), KP = D("k_p", d.K_P), NP = I("n_p", d.N_P), NM = I("n_m", d.N_M), KM = D("k_m", d.K_M),
            NExit = I("n_exit", d.N_EXIT), PercentileP = D("percentile_p", d.PERCENTILE_P), KIqr = D("k_iqr", d.K_IQR),
            MaxGapMinutes = MaxGap(d),
        };
        var cp = new ChangeParams
        {
            RocWindow = I("roc_window", d.ROC_WINDOW), RocBaselineWindow = I("roc_baseline_window", d.ROC_BASELINE_WINDOW),
            RocK = D("roc_k", d.ROC_K), FrequencyWindow = I("frequency_window", d.FREQUENCY_WINDOW),
            FrequencyMinCount = I("frequency_min_count", d.FREQUENCY_MIN_COUNT),
        };
        var w = new MaterialityWeights
        {
            WMagnitude = D("w_magnitude", d.W_MAGNITUDE), WDuration = D("w_duration", d.W_DURATION), WFrequency = D("w_frequency", d.W_FREQUENCY),
        };
        if (ep.Window < 1) throw new ArgumentException("window must be >= 1");
        if (cp.RocBaselineWindow < 1 || cp.FrequencyWindow < 1) throw new ArgumentException("window must be >= 1");
        return (ep, cp, w);
    }
}

public sealed class KeyError(string key) : Exception($"'{key}'");

/// <summary>One analysis with everything the routes need afterwards.</summary>
public sealed class AnalysisRun
{
    public required ExtractedSeries Series { get; init; }
    public required AnalysisResult Result { get; init; }
    public required ExtremeParams Ext { get; init; }
    public required ChangeParams Chg { get; init; }
    public required MaterialityWeights Weights { get; init; }
    public required string FilePath { get; init; }
    /// <summary>Readings removed by Max time gap (Python: gaps payload), or null.</summary>
    public GapsInfo? Gaps { get; set; }
    public List<Dictionary<string, object?>> RemovedRows { get; set; } = [];
}

/// <summary>Readings removed by Max time gap, side by side with the reading before each gap.</summary>
public sealed class GapsInfo
{
    public double MinGapMinutes { get; init; }
    public int IntervalMinutes { get; init; }
    public string MeasuredOn { get; init; } = "local time";
    public List<string> Columns { get; init; } = [];
    public List<Dictionary<string, object?>> Items { get; init; } = [];

    public Dictionary<string, object?> ToJson() => new()
    {
        ["min_gap_minutes"] = MinGapMinutes, ["interval_minutes"] = IntervalMinutes, ["measured_on"] = MeasuredOn,
        ["columns"] = Columns, ["items"] = Items,
    };
}

/// <summary>
/// The analysis pipeline of the API routes (Python: api._load_series_and_params, run_analysis wrapper,
/// _attach_series, _attach_reference, _gaps_payload).
/// </summary>
public static class AnalysisPipeline
{
    public static AnalysisRun Run(string path, AnalysisRequest req, AnalysisDefaults defaults)
    {
        var df = DataLoader.Read(path, req.Sheet);
        var series = DataLoader.ExtractSeries(df, req.TimestampColumn, req.ValueColumn, req.DateFrom, req.DateTo, req.Filters);
        if (series.Values.Length < 5) throw new DataLoadException("Need at least 5 numeric rows to run this analysis.");
        var (ep, cp, w) = req.Params(defaults);
        var groups = series.Groups;
        var result = groups is not null && groups.Count == series.Values.Length && groups.Distinct().Count() > 1
            ? ExtremeChangeEngine.RunGroupedAnalysis(series.Timestamps, series.Values, groups, ep, cp, w, series.GapTimes)
            : ExtremeChangeEngine.RunAnalysis(series.Timestamps, series.Values, ep, cp, w, series.GapTimes);
        try { AttachSeries(result, series); } catch (Exception) { /* chart labels never break an analysis */ }
        try { AttachReference(result, series); } catch (Exception) { /* nor the outside temperature */ }
        var run = new AnalysisRun { Series = series, Result = result, Ext = ep, Chg = cp, Weights = w, FilePath = path };
        (run.Gaps, run.RemovedRows) = GapsPayload(run);
        return run;
    }

    static void AttachReference(AnalysisResult res, ExtractedSeries s)
    {
        int n = s.Values.Length;
        var refName = s.Extras.Keys.FirstOrDefault(c => DataLoader.IsReferenceName(c) && s.Extras[c].Count == n);
        if (refName is null) return;
        var vals = s.Extras[refName].Select(v => v is null ? (double?)null : Convert.ToDouble(v, CultureInfo.InvariantCulture)).ToList();
        if (res.Table.Count != n && res.Keep.Length == n && res.Keep.Count(k => k) == res.Table.Count)
            vals = vals.Where((_, i) => res.Keep[i]).ToList();
        if (vals.Count == res.Table.Count && vals.Any(v => v is not null))
            res.Table.Reference = new ReferenceSeries(refName, vals);
    }

    static void AttachSeries(AnalysisResult res, ExtractedSeries s)
    {
        var ex = s.Extras;
        int n = s.Values.Length;
        string? idCol = ex.Keys.FirstOrDefault(c => DataLoader.IdNames.Contains(Py.Norm(c)) && ex[c].Count == n);
        var siteCols = ex.Keys.Where(c => DataLoader.PrimaryNames.Contains(Py.Norm(c)) && ex[c].Count == n).ToList();
        if (idCol is null && siteCols.Count == 0) return;
        var groups = s.Groups;
        bool several = groups is not null && groups.Count == n && groups.Distinct().Count() > 1;
        var blocks = new List<(int A, int B)>();
        int a = 0;
        for (int i = 1; i <= n; i++)
            if (i == n || (several && groups![i] != groups[a])) { blocks.Add((a, i)); a = i; }
        var per = several ? res.Summary.Groups : null;
        var list = new List<SeriesInfo>();
        for (int k = 0; k < blocks.Count; k++)
        {
            var (x, y) = blocks[k];
            string label;
            if (several) label = groups![x];
            else
            {
                var parts = new List<string>();
                foreach (var c in siteCols)
                    foreach (var v in ex[c].Skip(x).Take(y - x).Where(v => v is not null && (string)v! != "").Select(v => (string)v!).Distinct())
                        if (!parts.Contains(v)) parts.Add(v);
                label = string.Join(" - ", parts);
            }
            var ids = idCol is null ? [] : ex[idCol].Skip(x).Take(y - x).Where(v => v is not null && (string)v! != "")
                                                    .Select(v => (string)v!).Distinct().Order(StringComparer.Ordinal).ToList();
            string sensor = ids.Count == 1 ? ids[0] : ids.Count > 0 ? $"{ids.Count} sensor IDs" : "";
            if (several && sensor.Length > 0 && label.EndsWith(" - " + sensor)) label = label[..^(" - " + sensor).Length];
            list.Add(new SeriesInfo
            {
                Group = label, SensorId = sensor,
                RowCount = per is not null ? per[k].RowCount : res.Table.Count,
                ExtremePeriods = per is not null ? per[k].ExtremePeriods : res.Summary.ExtremePeriods,
            });
            if (per is not null) per[k].SensorId = sensor;
        }
        res.Summary.Series = list;
        res.Table.SeriesGroups = list;
    }

    /// <summary>
    /// One item per reading removed by Max time gap (the reading before and the removed reading), and the removed
    /// readings as listing rows; the listing columns are cut to the kept rows.
    /// </summary>
    static (GapsInfo?, List<Dictionary<string, object?>>) GapsPayload(AnalysisRun run)
    {
        var res = run.Result; var s = run.Series;
        if (res.Keep.All(k => k)) return (null, []);
        var meta = s.Meta;
        int n = s.Values.Length;
        var src = meta.SourceRows;
        var gm = res.GapMinutes;
        var steps = gm.Where(double.IsFinite).ToList();
        int interval = steps.Count > 0 ? Math.Max(1, (int)Py.RoundInt(Py.Median(steps))) : 15;
        var items = new List<Dictionary<string, object?>>();
        var removed = new List<Dictionary<string, object?>>();
        int num = 0;
        for (int i = 0; i < n; i++)
        {
            if (res.Keep[i]) continue;
            num++;
            int b = i - 1;
            double g = gm[i];
            double g2 = Py.Round(g, 2);
            var item = new Dictionary<string, object?>
            {
                ["Gap #"] = num,
                ["Before timestamp"] = b >= 0 ? s.Timestamps.Text(b) ?? "NaT" : null, ["Before value"] = b >= 0 ? s.Values[b] : null,
                ["Before source row"] = b >= 0 ? src?[b] : null,
                ["After timestamp"] = s.Timestamps.Text(i) ?? "NaT", ["After value"] = s.Values[i], ["After source row"] = src?[i],
                ["Gap minutes"] = g2, ["Gap hours"] = Py.Round(g2 / 60, 4),
                [$"Est. missing {interval}-min readings"] = (int)Math.Floor(g / interval),
            };
            foreach (var (c, vals) in meta.Context) item[$"Before: {c}"] = b >= 0 ? vals[b] : null;
            foreach (var (c, vals) in meta.Context) item[$"After: {c}"] = vals[i];
            items.Add(item);
            var row = new Dictionary<string, object?>
            {
                ["Timestamp"] = s.Timestamps.Text(i) ?? "NaT", ["Value"] = s.Values[i], ["State"] = "Removed (time gap)", ["TimeGap_min"] = g2,
            };
            foreach (var (c, v) in s.Extras) if (v.Count == n) row[c] = v[i];
            removed.Add(row);
        }
        if (s.Extras.Count > 0)
            s.Extras = s.Extras.Where(kv => kv.Value.Count == n)
                               .ToDictionary(kv => kv.Key, kv => kv.Value.Where((_, i) => res.Keep[i]).ToList());
        var gaps = new GapsInfo
        {
            MinGapMinutes = run.Ext.MaxGapMinutes, IntervalMinutes = interval,
            MeasuredOn = meta.UtcSeconds is not null ? "UTC" : "local time",
            Columns = items.Count > 0 ? items[0].Keys.ToList() : [], Items = items,
        };
        return (gaps, removed);
    }
}
