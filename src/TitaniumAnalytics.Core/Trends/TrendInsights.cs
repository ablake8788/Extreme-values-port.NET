using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;
using static TitaniumAnalytics.Core.Trends.Stats;

namespace TitaniumAnalytics.Core.Trends;

/// <summary>The readings the trends work on: sorted by time, without missing times or values.</summary>
public sealed class TrendData
{
    public required DateTime[] Ts { get; init; }
    public required double[] V { get; init; }
    public bool[]? Ext { get; init; }
    public int Count => V.Length;

    /// <summary>_prepare: Timestamp, Value, ExtremeFlag of an analysis table, sorted by time.</summary>
    public static TrendData From(AnalysisTable t)
    {
        var idx = new List<int>();
        for (int i = 0; i < t.Count; i++)
            if (t.Timestamp.Times?[i] is not null && !double.IsNaN(t.Value[i])) idx.Add(i);
        idx = idx.OrderBy(i => t.Timestamp.Times![i]!.Value).ToList();
        return new TrendData
        {
            Ts = idx.Select(i => t.Timestamp.Times![i]!.Value).ToArray(),
            V = idx.Select(i => t.Value[i]).ToArray(),
            Ext = idx.Select(i => t.ExtremeFlag[i]).ToArray(),
        };
    }

    public TrendData Where(Func<int, bool> keep)
    {
        var idx = Enumerable.Range(0, Count).Where(keep).ToArray();
        return new TrendData { Ts = idx.Select(i => Ts[i]).ToArray(), V = idx.Select(i => V[i]).ToArray(), Ext = Ext is null ? null : idx.Select(i => Ext[i]).ToArray() };
    }
}

/// <summary>Same-time comparison of each reading (Python: trend_insights.same_time).</summary>
public sealed record SameTime(double[] Expected, double[] Res, double[] Z, bool[] Flag);

/// <summary>
/// Port of trend_insights.py: trends, a next-day forecast and early-warning signals, calculated (no machine
/// learning) so the AI can explain them. compute_insights -> a JSON object with the same keys as Python.
///   monthly    one row per month (averages, daytime / night, daily swing, swings, jumps, stuck / missing hours ...)
///   same_time  each reading against the same weekday and time over the previous 4 weeks
///   forecast   tested adaptive forecast (Forecasting) or the simple forecast; early warnings
///   signals    plain-English findings with priority; health = equipment health (EquipmentHealth)
/// </summary>
public static class TrendInsights
{
    static readonly int[] DayHours = [12, 13, 14, 15, 16, 17];
    static readonly int[] NightHours = [23, 0, 1, 2, 3, 4, 5, 6];

    /// <summary>_fmt(v, u)</summary>
    public static string Fmt(double? v, string u = "")
    {
        if (v is not { } x) return "-";
        string s = Math.Abs(x) >= 1000 ? Fixed(x, 0) : Fixed(x, 2).TrimEnd('0').TrimEnd('.');
        return s + u;
    }

    public static double IntervalMinutes(TrendData d)
    {
        var steps = new List<double>();
        for (int i = 1; i < d.Count; i++) { double s = (d.Ts[i] - d.Ts[i - 1]).TotalSeconds / 60; if (s > 0) steps.Add(s); }
        return steps.Count > 0 ? Py.Median(steps) : double.NaN;
    }

    public static List<(int A, int B)> Runs(bool[] mask, int minLen)
    {
        var outL = new List<(int, int)>();
        int i = 0, n = mask.Length;
        while (i < n)
        {
            if (mask[i])
            {
                int j = i;
                while (j + 1 < n && mask[j + 1]) j++;
                if (j - i + 1 >= minLen) outL.Add((i, j));
                i = j + 1;
            }
            else i++;
        }
        return outL;
    }

    // ------------------------------------------------------------------ same-time baseline
    public static SameTime SameTimeBaseline(TrendData d, double interval, bool daily)
    {
        int n = d.Count;
        var slot = new long[n];
        int step = Math.Max(1, (int)Py.RoundInt(interval));
        for (int i = 0; i < n; i++)
        {
            var t = d.Ts[i];
            if (daily) slot[i] = Dow(t);
            else
            {
                double mins = t.Hour * 60 + t.Minute + t.Second / 60.0;
                long r = (long)(Math.Round(mins / step, MidpointRounding.ToEven) * step);
                slot[i] = Dow(t) * 1440L + ((r % 1440) + 1440) % 1440;
            }
        }
        var exp = Enumerable.Repeat(double.NaN, n).ToArray();
        var spread = Enumerable.Repeat(double.NaN, n).ToArray();
        var res = new double[n];
        var groups = Enumerable.Range(0, n).GroupBy(i => slot[i]).ToList();
        foreach (var g in groups)
        {
            var idx = g.ToList();
            var shifted = new List<double> { double.NaN };
            shifted.AddRange(idx.Take(idx.Count - 1).Select(i => d.V[i]));
            var med = RollingMedian(shifted, 4, 2);
            for (int k = 0; k < idx.Count; k++) exp[idx[k]] = med[k];
        }
        for (int i = 0; i < n; i++) res[i] = d.V[i] - exp[i];
        foreach (var g in groups)
        {
            var idx = g.ToList();
            var shifted = new List<double> { double.NaN };
            shifted.AddRange(idx.Take(idx.Count - 1).Select(i => Math.Abs(res[i])));
            var med = RollingMedian(shifted, 8, 3);
            for (int k = 0; k < idx.Count; k++) spread[idx[k]] = med[k] * 1.4826;
        }
        double floor = double.PositiveInfinity;
        for (int i = 1; i < n; i++) { double dd = Math.Abs(d.V[i] - d.V[i - 1]); if (dd > 0 && dd < floor) floor = dd; }
        if (double.IsPositiveInfinity(floor)) floor = 0;
        double lower = Math.Max(floor, 1e-9);
        var z = new double[n]; var flag = new bool[n];
        for (int i = 0; i < n; i++)
        {
            double sp = double.IsNaN(spread[i]) ? double.NaN : Math.Max(spread[i], lower);
            z[i] = res[i] / sp;
            flag[i] = Math.Abs(z[i]) >= 3;
        }
        return new SameTime(exp, res, z, flag);
    }

    // ------------------------------------------------------------------ forecast
    /// <summary>Value at the same time one day earlier (nearest reading within half an interval).</summary>
    static double[] LagDay(TrendData d, double interval)
    {
        long tol = (long)Math.Round(Math.Max(interval / 2, 1) * 60e9);   // ns
        int n = d.Count;
        var k = d.Ts.Select(t => (t.Ticks - DateTime.UnixEpoch.Ticks) * 100).ToArray();
        var bk = k.Select(x => x + 86_400_000_000_000L).ToArray();
        var outA = new double[n];
        for (int i = 0; i < n; i++)
        {
            long q = k[i];
            int lo = 0, hi = n;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (bk[mid] <= q) lo = mid + 1; else hi = mid; }
            int back = lo - 1;
            lo = 0; hi = n;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (bk[mid] < q) lo = mid + 1; else hi = mid; }
            int fwd = lo < n ? lo : -1;
            long bd = back >= 0 ? q - bk[back] : long.MaxValue, fd = fwd >= 0 ? bk[fwd] - q : long.MaxValue;
            int pick = fd < bd ? fwd : back;
            long dist = Math.Min(bd, fd);
            outA[i] = pick >= 0 && dist <= tol ? d.V[pick] : double.NaN;
        }
        return outA;
    }

    static JsonObject Forecast(TrendData d, SameTime st, double interval, bool daily, string units)
    {
        if (!daily)
        {
            JsonObject? v2 = null;
            double[]? pred = null;
            try { (v2, pred) = Forecasting.ForecastV2(d, interval, units); } catch (Exception) { v2 = null; }
            if (v2 is not null) return WithWarnings(d, v2, pred!, daily);
        }
        return SimpleForecast(d, st, interval, daily, units);
    }

    static (int Outside, int Last7, List<(int A, int B)> Runs, int MinRun, JsonArray Warnings) EarlyWarnings(TrendData d, double band, double[] pred, bool daily)
    {
        var end = d.Ts[^1];
        int n = d.Count;
        var last7 = new bool[n]; var outside = new bool[n];
        for (int i = 0; i < n; i++)
        {
            last7[i] = d.Ts[i] >= end.AddDays(-7);
            outside[i] = last7[i] && double.IsFinite(pred[i]) && Math.Abs(d.V[i] - pred[i]) > band;
        }
        int minRun = daily ? 2 : 4;
        var runs = Runs(outside, minRun);
        var warnings = new JsonArray();
        foreach (var (a, b) in runs.Skip(Math.Max(0, runs.Count - 5)))
        {
            int kmax = a;
            for (int i = a; i <= b; i++) if (Math.Abs(d.V[i] - pred[i]) > Math.Abs(d.V[kmax] - pred[kmax])) kmax = i;
            warnings.Add(new JsonObject
            {
                ["time"] = Py.TimestampStr(d.Ts[a])[..16], ["until"] = Py.TimestampStr(d.Ts[b])[..16], ["readings"] = b - a + 1,
                ["value"] = J(R(d.V[kmax])), ["expected"] = J(R(pred[kmax])), ["difference"] = J(R(d.V[kmax] - pred[kmax])),
            });
        }
        return (outside.Count(x => x), last7.Count(x => x), runs, minRun, warnings);
    }

    static JsonObject WithWarnings(TrendData d, JsonObject fc, double[] pred, bool daily)
    {
        double band = fc["range_plus_minus"]!.GetValue<double>();
        var (outside, last7, runs, minRun, warnings) = EarlyWarnings(d, band, pred, daily);
        fc["outside_range_last_7_days"] = outside;
        fc["readings_last_7_days"] = last7;
        fc["warning_runs"] = runs.Count;
        fc["min_run"] = minRun;
        fc["run_rule"] = $"{minRun} or more readings in a row outside the range";
        fc["warnings"] = warnings;
        return fc;
    }

    static JsonObject SimpleForecast(TrendData d, SameTime st, double interval, bool daily, string units)
    {
        var end = d.Ts[^1];
        int n = d.Count;
        var recent = d.Ts.Select(t => t >= end.AddDays(-28)).ToArray();
        var cand = new List<(string Name, double[] Pred)>();
        if (!daily) cand.Add(("same time yesterday", LagDay(d, interval)));
        cand.Add(("same weekday and time, last 4 weeks", st.Expected));
        string? best = null; double[]? bestErr = null;
        var errs = new List<(string, double[])>();
        foreach (var (name, pred) in cand)
        {
            var e = Enumerable.Range(0, n).Where(i => recent[i]).Select(i => Math.Abs(d.V[i] - pred[i])).Where(double.IsFinite).ToArray();
            if (e.Length >= 10)
            {
                errs.Add((name, e));
                if (best is null || Py.Mean(e) < Py.Mean(bestErr!)) { best = name; bestErr = e; }
            }
        }
        if (best is null) return new JsonObject { ["available"] = false, ["reason"] = "Not enough history (needs at least two weeks)." };
        double band = Quantile(bestErr!, 0.98);
        var predAll = cand.First(c => c.Name == best).Pred;
        var (outside, last7, runs, minRun, warnings) = EarlyWarnings(d, band, predAll, daily);
        var rows = new JsonArray();
        if (daily)
        {
            for (int k = 1; k <= 7; k++)
            {
                var day = end.AddDays(k).Date;
                var same = Enumerable.Range(0, n).Where(i => Dow(d.Ts[i]) == Dow(day) && d.Ts[i] >= day.AddDays(-28)).Select(i => d.V[i]).ToList();
                double c = same.Count > 0 ? Py.Median(same) : Py.Median(d.V.Skip(Math.Max(0, n - 7)));
                rows.Add(new JsonObject { ["time"] = day.ToString("yyyy-MM-dd", Inv), ["expected"] = J(R(c)), ["low"] = J(R(c - band)), ["high"] = J(R(c + band)) });
            }
        }
        else
        {
            Dictionary<int, double> hourly;
            if (best.StartsWith("same weekday"))
            {
                var nxt = end.AddDays(1);
                hourly = Enumerable.Range(0, n).Where(i => Dow(d.Ts[i]) == Dow(nxt) && d.Ts[i] >= end.AddDays(-28))
                                   .GroupBy(i => d.Ts[i].Hour).ToDictionary(g => g.Key, g => Py.Median(g.Select(i => d.V[i])));
            }
            else
                hourly = Enumerable.Range(0, n).Where(i => d.Ts[i] > end.AddDays(-1))
                                   .GroupBy(i => d.Ts[i].Hour).ToDictionary(g => g.Key, g => Py.Median(g.Select(i => d.V[i])));
            var start = FloorHour(end.AddHours(1));
            for (int k = 0; k < 24; k++)
            {
                var t = start.AddHours(k);
                if (!hourly.TryGetValue(t.Hour, out var c) || !double.IsFinite(c)) continue;
                rows.Add(new JsonObject { ["time"] = t.ToString("yyyy-MM-dd HH:00", Inv), ["expected"] = J(R(c)), ["low"] = J(R(c - band)), ["high"] = J(R(c + band)) });
            }
        }
        var me = new JsonObject();
        foreach (var (k, v) in errs) me[k] = J(R(Py.Mean(v)));
        return new JsonObject
        {
            ["available"] = true, ["method"] = best, ["typical_error"] = J(R(Py.Mean(bestErr!))), ["range_plus_minus"] = J(R(band)),
            ["methods_error"] = me, ["outside_range_last_7_days"] = outside, ["readings_last_7_days"] = last7,
            ["warning_runs"] = runs.Count, ["min_run"] = minRun, ["run_rule"] = $"{minRun} or more readings in a row outside the range",
            ["warnings"] = warnings, ["next"] = rows, ["units"] = units,
        };
    }

    internal static DateTime FloorHour(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, 0, 0);

    // ------------------------------------------------------------------ monthly
    public static List<JsonObject> Monthly(TrendData d, SameTime st, double interval, bool daily)
    {
        int n = d.Count;
        double perDay = interval > 0 ? 1440 / interval : 1;
        int flatMin = Math.Max(6, (int)Py.RoundInt(perDay / 4));
        var same = new bool[n];
        for (int i = 1; i < n; i++) same[i] = d.V[i] == d.V[i - 1];
        var stuck = new bool[n];
        foreach (var (a, b) in Runs(same, flatMin - 1))
            for (int i = Math.Max(0, a - 1); i <= b; i++) stuck[i] = true;
        var miss = new double[n]; var diff = new double[n];
        diff[0] = double.NaN;
        for (int i = 1; i < n; i++)
        {
            double gap = (d.Ts[i] - d.Ts[i - 1]).TotalSeconds / 60;
            miss[i] = gap > 3 * interval ? (gap - interval) / 60 : 0.0;
            diff[i] = d.V[i] - d.V[i - 1];
        }
        var nzd = diff.Where(x => double.IsFinite(x) && x != 0).Select(Math.Abs).ToArray();
        double bigThr = nzd.Length > 0 ? Quantile(nzd, 0.95) : double.PositiveInfinity;
        var big = diff.Select(x => Math.Abs(double.IsNaN(x) ? 0 : x) >= bigThr).ToArray();
        var rows = new List<JsonObject>();
        foreach (var g in Enumerable.Range(0, n).GroupBy(i => (d.Ts[i].Year, d.Ts[i].Month)).OrderBy(g => g.Key))
        {
            var idx = g.ToList();
            var (y, m) = g.Key;
            int ndays = idx.Select(i => d.Ts[i].Date).Distinct().Count();
            var signs = new List<int>();
            for (int k = 0; k < idx.Count; k++)
            {
                double dv = k == 0 ? 0 : d.V[idx[k]] - d.V[idx[k - 1]];
                int sg = Math.Sign(dv);
                if (sg != 0) signs.Add(sg);
            }
            int rev = 0;
            for (int k = 1; k < signs.Count; k++) if (signs[k] != signs[k - 1]) rev++;
            bool full = ndays >= 0.6 * DateTime.DaysInMonth(y, m);
            var row = new JsonObject
            {
                ["month"] = MonthLabel(y, m), ["key"] = MonthKey(y, m), ["full"] = full, ["days"] = ndays, ["readings"] = idx.Count,
                ["average"] = J(R(Py.Mean(idx.Select(i => d.V[i])))),
            };
            if (!daily)
            {
                row["daytime"] = J(R(Py.Mean(idx.Where(i => DayHours.Contains(d.Ts[i].Hour)).Select(i => d.V[i]))));
                row["night"] = J(R(Py.Mean(idx.Where(i => NightHours.Contains(d.Ts[i].Hour)).Select(i => d.V[i]))));
                row["daily_swing"] = J(R(Py.Mean(idx.GroupBy(i => d.Ts[i].Date).OrderBy(x => x.Key).Select(x => x.Max(i => d.V[i]) - x.Min(i => d.V[i])))));
                row["swings_per_day"] = J(R(rev / (double)Math.Max(ndays, 1), 1));
                row["large_jumps_per_day"] = J(R(idx.Count(i => big[i]) / (double)Math.Max(ndays, 1), 1));
            }
            else row["swings_per_day"] = null;
            row["stuck_hours"] = J(R(idx.Count(i => stuck[i]) * interval / 60, 1));
            row["missing_hours"] = J(R(Py.PairwiseSum(idx.Select(i => miss[i]).ToArray(), 0, idx.Count), 1));
            if (d.Ext is not null) row["extreme_pct"] = J(R(100 * (idx.Count(i => d.Ext[i]) / (double)idx.Count), 1));
            row["same_time_flag_pct"] = J(R(100 * (idx.Count(i => st.Flag[i]) / (double)idx.Count), 1));
            rows.Add(row);
        }
        return rows;
    }

    // ------------------------------------------------------------------ signals
    static double? D(JsonNode? n) => n is null ? null : n.GetValue<double>();
    static string S(JsonNode? n) => n?.ToString() ?? "";

    static JsonObject Sig(string priority, string title, string text) => new() { ["priority"] = priority, ["title"] = title, ["text"] = text };

    public static List<JsonObject> Signals(List<JsonObject> rows, JsonObject fc, double? stPct, double? engPct, double[] values, string units, bool daily)
    {
        var outL = new List<JsonObject>();
        var full = rows.Where(r => r["full"]!.GetValue<bool>()).ToList();
        double level = values.Length > 1 ? Py.Std(values) : 0.0;
        var byk = rows.ToDictionary(r => S(r["key"]));
        var metrics = !daily ? new[] { ("daytime", "daytime average"), ("night", "night average") } : new[] { ("average", "monthly average") };
        var cands = new List<(double Dlt, JsonObject R, JsonObject Prev, string K, string Label)>();
        foreach (var r in full)
        {
            var parts = S(r["key"]).Split('-');
            if (!byk.TryGetValue($"{int.Parse(parts[0]) - 1}-{parts[1]}", out var prev) || !prev["full"]!.GetValue<bool>()) continue;
            foreach (var (k, label) in metrics)
            {
                var a = D(r[k]); var b = D(prev[k]);
                if (a is null || b is null) continue;
                double dlt = a.Value - b.Value;
                if (Math.Abs(dlt) >= 0.25 * level) cands.Add((dlt, r, prev, k, label));
            }
        }
        var shown = new HashSet<(string, bool)>();
        foreach (var (dlt, r, prev, k, label) in cands.OrderBy(c => -Math.Abs(c.Dlt)))
        {
            if (shown.Contains((k, dlt > 0)) || shown.Count >= 2) continue;
            shown.Add((k, dlt > 0));
            outL.Add(Sig("Medium", "Year-on-year change",
                $"{S(r["month"])} {label} was {Fmt(D(r[k]), units)}, {(dlt > 0 ? "up" : "down")} {Fmt(Math.Abs(dlt), units)} " +
                $"from {S(prev["month"])} ({Fmt(D(prev[k]), units)}). A setpoint or schedule change is the usual explanation " +
                "- a hypothesis to check."));
        }
        if (!daily && full.Count > 0)
        {
            var r = full[^1];
            var parts = S(r["key"]).Split('-');
            if (byk.TryGetValue($"{int.Parse(parts[0]) - 1}-{parts[1]}", out var prev)
                && D(prev["swings_per_day"]) is { } ps && ps != 0 && D(r["swings_per_day"]) is { } rs && rs != 0 && rs >= 1.3 * ps)
                outL.Add(Sig("High", "More up/down swings than last year",
                    $"{S(r["month"])} had {Fmt(rs)} up/down swings per day against {Fmt(ps)} in " +
                    $"{S(prev["month"])} ({Py.RoundInt(100 * (rs / ps - 1))}% more). More frequent up/down " +
                    "movement can mean control-loop hunting or short cycling - a hypothesis to check."));
        }
        void Trend(string key, string label, string prio)
        {
            if (full.Count < 6) return;
            var recent = full.Skip(full.Count - 3).Select(r => D(r[key])).Where(x => x is not null).Select(x => x!.Value).ToList();
            var before = full.Skip(Math.Max(0, full.Count - 9)).Take(Math.Max(0, Math.Min(full.Count, 9) - 3))
                             .Select(r => D(r[key])).Where(x => x is not null).Select(x => x!.Value).ToList();
            if (recent.Count < 2 || before.Count < 3) return;
            double a = Py.Mean(recent), b = Py.Mean(before);
            if (b > 0 && a >= 1.3 * b)
                outL.Add(Sig(prio, $"Rising {label}",
                    $"Average {label} in the last 3 months ({S(full[^3]["month"])} to {S(full[^1]["month"])}) is " +
                    $"{Fmt(a)} per day, {Py.RoundInt(100 * (a / b - 1))}% above the 6 months before ({Fmt(b)}). " +
                    (key == "swings_per_day"
                        ? "More frequent up/down movement can mean control-loop hunting or short cycling - a hypothesis to check."
                        : "A wider daily range means harder recovery each day - check schedules and setpoints.")));
        }
        if (!daily) { Trend("swings_per_day", "up/down swings", "High"); Trend("daily_swing", "daily swing", "Medium"); }
        var stuckRows = rows.Where(r => (D(r["stuck_hours"]) ?? 0) >= 24).ToList();
        if (stuckRows.Count > 0)
            outL.Add(Sig("Medium", "Stuck readings",
                "Readings did not change for 24 hours or more in total in " + string.Join(", ", stuckRows.Take(6).Select(r => S(r["month"])))
                + (stuckRows.Count > 6 ? " and more" : "") + " - check the sensor and how the data is exported."));
        var missRows = rows.Where(r => (D(r["missing_hours"]) ?? 0) >= 24).ToList();
        if (missRows.Count > 0)
            outL.Add(Sig("Medium", "Missing data",
                "24 hours or more of readings are missing in " + string.Join(", ", missRows.Take(6).Select(r => $"{S(r["month"])} ({Fmt(D(r["missing_hours"]))} h)"))
                + " - check communication with the meter or controller."));
        if (fc["available"]?.GetValue<bool>() == true && (fc["warning_runs"]?.GetValue<int>() ?? 0) > 0)
        {
            var w = (fc["warnings"] as JsonArray)![^1]!;
            int wr = fc["warning_runs"]!.GetValue<int>();
            outL.Add(Sig(wr >= 3 ? "High" : "Medium", "Early warning",
                $"In the last 7 days readings left the expected range (±{Fmt(D(fc["range_plus_minus"]), units)}) " +
                $"{wr} time(s) for {fc["min_run"]} or more readings in a row; latest " +
                $"{S(w["time"])} to {S(w["until"])}: {Fmt(D(w["value"]), units)} where about {Fmt(D(w["expected"]), units)} was expected."));
        }
        if (engPct is not null && stPct is not null && engPct > 2 * Math.Max(stPct.Value, 0.1))
            outL.Add(Sig("Low", "Most flags follow the regular schedule",
                $"The analysis flags {Fmt(engPct)}% of readings as Extreme, but only {Fmt(stPct)}% stand out against " +
                "the same weekday and time in the previous 4 weeks: most flags are the normal daily schedule."));
        return SortByPriority(outL);
    }

    internal static List<JsonObject> SortByPriority(IEnumerable<JsonObject> s)
    {
        var order = new Dictionary<string, int> { ["High"] = 0, ["Medium"] = 1, ["Low"] = 2 };
        return s.OrderBy(x => order[S(x["priority"])]).ToList();
    }

    // ------------------------------------------------------------------ entry
    /// <summary>compute_insights(df, units) for an analysis table.</summary>
    public static JsonObject Compute(AnalysisTable table, string units = "")
    {
        var d = TrendData.From(table);
        if (d.Count < 50) return new JsonObject { ["available"] = false, ["reason"] = "Too few readings for trends (at least 50 are needed)." };
        double interval = IntervalMinutes(d);
        bool daily = double.IsFinite(interval) && interval >= 1440 * 0.9;
        var st = SameTimeBaseline(d, interval, daily);
        var rows = Monthly(d, st, interval, daily);
        var fc = Forecast(d, st, interval, daily, units);
        double? stPct = R(100 * (st.Flag.Count(f => f) / (double)st.Flag.Length), 1);
        double? engPct = d.Ext is not null ? R(100 * (d.Ext.Count(f => f) / (double)d.Count), 1) : null;
        var sig = Signals(rows, fc, stPct, engPct, d.V, units, daily);
        JsonObject health;
        try { health = EquipmentHealth.Compute(d, rows, interval, daily, units); }
        catch (Exception ex) { health = new JsonObject { ["available"] = false, ["reason"] = $"Equipment health not calculated: {ex.Message}" }; }
        if (health["signals"] is JsonArray hs && hs.Count > 0)
            sig = SortByPriority(sig.Concat(hs.Select(x => (JsonObject)x!.DeepClone())));
        return new JsonObject
        {
            ["available"] = true, ["units"] = units, ["interval_minutes"] = J(R(interval, 2)), ["daily_data"] = daily,
            ["period"] = new JsonArray(Py.TimestampStr(d.Ts[0])[..16], Py.TimestampStr(d.Ts[^1])[..16]),
            ["monthly"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()),
            ["same_time"] = new JsonObject
            {
                ["flag_pct"] = J(stPct), ["engine_extreme_pct"] = J(engPct),
                ["rule"] = "same weekday and time, median of the previous 4 weeks; |z| >= 3",
            },
            ["forecast"] = fc, ["signals"] = new JsonArray(sig.Select(x => (JsonNode)x).ToArray()), ["health"] = health,
            ["definitions"] = new JsonObject
            {
                ["daytime"] = "12:00-17:59", ["night"] = "23:00-06:59",
                ["swings_per_day"] = "changes of direction (up to down or down to up) per day",
                ["large_jumps_per_day"] = "changes larger than the top 5% of all changes",
                ["stuck_hours"] = "hours in runs of an unchanged value (6+ readings or a quarter of a day)",
                ["missing_hours"] = "hours in gaps longer than 3 reading intervals",
                ["recovery_min"] = "morning recovery: minutes from 20% to 80% of the way from the night level " +
                                   "(01:00-05:59) to the occupied level (12:00-17:59), 03:00-12:00",
                ["cycles_per_day"] = "up/down cycles per day with a move of at least 3 typical steps (noise ignored)",
            },
        };
    }

    /// <summary>compact(ins): a smaller copy for the AI.</summary>
    public static JsonObject Compact(JsonObject ins)
    {
        if (ins["available"]?.GetValue<bool>() != true) return ins;
        var keep = (JsonObject)ins.DeepClone();
        keep["monthly"] = new JsonArray((ins["monthly"] as JsonArray)!.Select(r =>
        {
            var o = (JsonObject)r!.DeepClone();
            o.Remove("key"); o.Remove("full"); o.Remove("days");
            return (JsonNode)o;
        }).ToArray());
        if (keep["health"] is JsonObject h) h.Remove("signals");
        return keep;
    }
}
