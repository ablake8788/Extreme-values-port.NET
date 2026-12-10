using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Util;
using static TitaniumAnalytics.Core.Trends.Stats;

namespace TitaniumAnalytics.Core.Trends;

/// <summary>
/// Port of equipment_health.py: morning recovery time, significant cycles per day, Mann-Kendall / Theil-Sen trend
/// tests of the health measures with a projection for worsening ones, and a 0-100 health score per month
/// (against the same month a year earlier). Adds recovery_min, not_recovered_pct, setback_depth, recovery_rate,
/// cycles_per_day and health_score to the monthly rows.
/// </summary>
public static class EquipmentHealth
{
    const int LevelSteps = 4, CycleSteps = 3, MinMonths = 6, MinScoredMonths = 4, ServiceLevel = 60, WatchLevel = 80;
    const double PSignificant = 0.05, LimitFactor = 1.5;
    static readonly (string Key, string Label, string Unit, bool WorseUp, string Prio)[] Measures =
    [
        ("recovery_min", "morning recovery time", "min", true, "High"),
        ("recovery_rate", "recovery rate", "u/h", false, "High"),
        ("not_recovered_pct", "days not recovered by noon", "%", true, "High"),
        ("setback_depth", "setback depth (occupied minus night level)", "u", true, "Low"),
        ("cycles_per_day", "significant up/down cycles per day", "", true, "High"),
        ("daily_swing", "daily swing", "u", true, "Medium"),
        ("same_time_flag_pct", "readings unusual for their weekday and time", "%", true, "Medium"),
        ("stuck_hours", "stuck-reading hours", "h", true, "Medium"),
        ("missing_hours", "missing-data hours", "h", true, "Medium"),
    ];
    static readonly (string Key, string Label, double Points, string How, double FullAt)[] ScoreParts =
    [
        ("recovery_min", "morning recovery time", 40, "ratio", 2.0),
        ("recovery_rate", "recovery rate", 20, "inverse", 2.0),
        ("cycles_per_day", "cycles per day", 15, "ratio", 2.0),
        ("not_recovered_pct", "days not recovered by noon", 15, "diff", 50.0),
        ("same_time_flag_pct", "unusual readings for the time", 10, "ratio", 2.0),
    ];

    static double? D(JsonNode? n) => n is null ? null : n.GetValue<double>();

    public static double TypicalStep(double[] v)
    {
        var dd = new List<double>();
        for (int i = 1; i < v.Length; i++) { double x = Math.Abs(v[i] - v[i - 1]); if (double.IsFinite(x) && x > 0) dd.Add(x); }
        return dd.Count > 0 ? Py.Median(dd) : 0.0;
    }

    sealed record RecDay(DateTime Day, string Direction, double Night, double Occupied, double Minutes, string? Start)
    {
        public double Depth => Math.Abs(Occupied - Night);
        public double Rate => Minutes > 0 ? 0.6 * Depth / (Minutes / 60.0) : double.NaN;
    }

    static List<RecDay> RecoveryDays(TrendData d, double step)
    {
        var outL = new List<RecDay>();
        if (step <= 0) return outL;
        foreach (var g in Enumerable.Range(0, d.Count).GroupBy(i => d.Ts[i].Date).OrderBy(g => g.Key))
        {
            var idx = g.ToList();
            var nv = idx.Where(i => d.Ts[i].Hour is >= 1 and <= 5).Select(i => d.V[i]).ToList();
            var ov = idx.Where(i => d.Ts[i].Hour is >= 12 and <= 17).Select(i => d.V[i]).ToList();
            if (nv.Count < 3 || ov.Count < 3) continue;
            double night = Py.Median(nv), occ = Py.Median(ov), diff = occ - night;
            if (Math.Abs(diff) < LevelSteps * step) continue;
            var m = idx.Where(i => d.Ts[i].Hour >= 3 && d.Ts[i].Hour < 12).ToList();
            if (m.Count < 3) continue;
            var prog = m.Select(i => (d.V[i] - night) / diff).ToArray();
            int end = Array.FindIndex(prog, p => p >= 0.8);
            string dir = diff > 0 ? "up" : "down";
            if (end < 0) { outL.Add(new RecDay(g.Key, dir, night, occ, double.NaN, null)); continue; }
            int start = -1;
            for (int k = 0; k < end; k++) if (prog[k] <= 0.2) start = k;
            if (start < 0) continue;
            double mins = (d.Ts[m[end]] - d.Ts[m[start]]).TotalMinutes;
            outL.Add(new RecDay(g.Key, dir, night, occ, mins, d.Ts[m[start]].ToString("HH:mm", Inv)));
        }
        return outL;
    }

    /// <summary>Peaks / troughs where the direction turns after a move of at least threshold (zigzag filter).</summary>
    public static bool[] CycleTurns(double[] v, double threshold)
    {
        int n = v.Length;
        var turn = new bool[n];
        var fin = Enumerable.Range(0, n).Where(i => double.IsFinite(v[i])).ToList();
        if (fin.Count < 3 || threshold <= 0) return turn;
        int hi = fin[0], lo = fin[0], ext = fin[0], trend = 0;
        foreach (int i in fin.Skip(1))
        {
            double x = v[i];
            if (trend == 0)
            {
                if (x > v[hi]) hi = i;
                if (x < v[lo]) lo = i;
                if (v[hi] - v[lo] >= threshold) { if (hi > lo) { trend = 1; ext = hi; } else { trend = -1; ext = lo; } }
            }
            else if (trend == 1)
            {
                if (x >= v[ext]) ext = i;
                else if (v[ext] - x >= threshold) { turn[ext] = true; trend = -1; ext = i; }
            }
            else
            {
                if (x <= v[ext]) ext = i;
                else if (x - v[ext] >= threshold) { turn[ext] = true; trend = 1; ext = i; }
            }
        }
        return turn;
    }

    /// <summary>(S, two-sided p) of the Mann-Kendall test with the tie correction.</summary>
    public static (double S, double P) MannKendall(IReadOnlyList<double> y)
    {
        int n = y.Count;
        double s = 0;
        for (int i = 0; i < n - 1; i++) for (int j = i + 1; j < n; j++) s += Math.Sign(y[j] - y[i]);
        double ties = y.GroupBy(x => x).Select(g => (double)g.Count()).Sum(c => c * (c - 1) * (2 * c + 5));
        double var = (n * (n - 1.0) * (2 * n + 5) - ties) / 18.0;
        if (var <= 0) return (s, 1.0);
        double z = s > 0 ? (s - 1) / Math.Sqrt(var) : s < 0 ? (s + 1) / Math.Sqrt(var) : 0.0;
        return (s, Erfc(Math.Abs(z) / Math.Sqrt(2)));
    }

    /// <summary>(slope, intercept): median of the pairwise slopes, median of y - slope x.</summary>
    public static (double Slope, double Intercept) TheilSen(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        var sl = new List<double>();
        for (int i = 0; i < x.Count; i++) for (int j = i + 1; j < x.Count; j++) if (x[j] != x[i]) sl.Add((y[j] - y[i]) / (x[j] - x[i]));
        if (sl.Count == 0) return (0.0, Py.Median(y));
        double b = Py.Median(sl);
        return (b, Py.Median(Enumerable.Range(0, x.Count).Select(i => y[i] - b * x[i])));
    }

    /// <summary>_fmt of equipment_health.py (units: % / min / h or the measure's units).</summary>
    static string Fmt(double? v, string u = "")
    {
        if (v is not { } x) return "-";
        string s = Math.Abs(x) >= 100 ? Fixed(x, 0) : Fixed(x, 2).TrimEnd('0').TrimEnd('.');
        return s + (u == "%" ? "%" : u is "min" or "h" ? $" {u}" : u);
    }

    static string MonthOf(int ord) { var (y, m) = Ym(ord); return MonthLabel(y, m); }
    static (int Y, int M) Ym(int ord) { int y = (int)Math.Floor(ord / 12.0); return (1970 + y, ord - y * 12 + 1); }
    static int Ord(string key) { var p = key.Split('-'); return MonthOrdinal(int.Parse(p[0]), int.Parse(p[1])); }

    static List<JsonObject> TrendTests(List<JsonObject> rows, string units)
    {
        var full = rows.Where(r => r["full"]!.GetValue<bool>()).ToList();
        var outL = new List<JsonObject>();
        foreach (var (key, label, unit, worseUp, prio) in Measures)
        {
            var pts = full.Where(r => D(r[key]) is not null).Select(r => (X: (double)Ord(r["key"]!.ToString()), Y: D(r[key])!.Value, M: r["month"]!.ToString())).ToList();
            if (pts.Count < MinMonths) continue;
            var x = pts.Select(p => p.X).ToList(); var y = pts.Select(p => p.Y).ToList();
            if (y.Max() - y.Min() == 0) continue;
            var (_, p) = MannKendall(y);
            var (slope, icpt) = TheilSen(x, y);
            bool sig = p < PSignificant && slope != 0;
            string direction = sig && slope > 0 ? "rising" : sig && slope < 0 ? "falling" : "no clear trend";
            bool worse = sig && ((slope > 0) == worseUp);
            string u = unit == "u" ? units : unit == "u/h" ? (units.Length > 0 ? $"{units}/h" : "per h") : unit;
            var t = new JsonObject
            {
                ["key"] = key, ["measure"] = label, ["unit"] = u, ["months"] = pts.Count, ["first"] = pts[0].M, ["last"] = pts[^1].M,
                ["slope_per_month"] = J(R(slope, 3)), ["p_value"] = J(R(p, 4)), ["significant"] = sig, ["direction"] = direction,
                ["worsening"] = worse, ["priority"] = prio, ["projection"] = null,
            };
            if (worse)
            {
                double bas = Py.Mean(y.Take(6));
                double now = icpt + slope * x[^1];
                if (bas > 0)
                {
                    double limit = slope > 0 ? LimitFactor * bas : bas / LimitFactor;
                    string factor = slope > 0 ? $"{G(LimitFactor)} x" : $"1/{G(LimitFactor)} of";
                    if (slope > 0 ? now >= limit : now <= limit)
                        t["projection"] = new JsonObject
                        {
                            ["limit"] = J(R(limit)), ["already"] = true,
                            ["text"] = $"already {(slope > 0 ? "above" : "below")} {factor} its level in the first 6 months ({Fmt(bas, u)})",
                        };
                    else
                    {
                        int months = (int)Math.Ceiling((limit - now) / slope);
                        string when = MonthOf((int)x[^1] + months);
                        t["projection"] = new JsonObject
                        {
                            ["limit"] = J(R(limit)), ["already"] = false, ["months"] = months, ["month"] = when,
                            ["text"] = $"at this rate it reaches {Fmt(limit, u)} ({factor} its level in the first 6 months) around {when}",
                        };
                    }
                }
            }
            outL.Add(t);
        }
        return outL;
    }

    static double? Worse(string how, double v, double b, double fullAt) => how switch
    {
        "ratio" => b <= 0 ? null : (v / b - 1) / (fullAt - 1),
        "inverse" => b <= 0 ? null : v > 0 ? (b / v - 1) / (fullAt - 1) : 1.0,
        _ => (v - b) / fullAt,
    };

    static JsonObject HealthScore(List<JsonObject> rows)
    {
        var full = rows.Where(r => r["full"]!.GetValue<bool>()).ToDictionary(r => r["key"]!.ToString());
        if (!full.Values.Any(r => r["recovery_min"] is not null || r["cycles_per_day"] is not null))
            return new JsonObject { ["available"] = false, ["reason"] = "No equipment measures (recovery or cycling) for this data." };
        var scored = new List<(string Month, string Key, double Score, JsonObject Lost)>();
        foreach (var key in full.Keys.Order(StringComparer.Ordinal))
        {
            var r = full[key];
            var (y, m) = Ym(Ord(key) - 12);
            if (!full.TryGetValue(MonthKey(y, m), out var prev)) continue;
            double lost = 0, have = 0;
            var detail = new JsonObject();
            foreach (var (k, _, pts, how, fullAt) in ScoreParts)
            {
                var v = D(r[k]); var b = D(prev[k]);
                if (v is null || b is null) continue;
                var w = Worse(how, v.Value, b.Value, fullAt);
                if (w is null) continue;
                double wc = Math.Min(Math.Max(w.Value, 0.0), 1.0);
                lost += pts * wc; have += pts;
                detail[k] = J(R(pts * wc, 1));
            }
            if (have >= 40)
            {
                double sc = 100 * (1 - lost / have);
                r["health_score"] = J(R(sc, 0));
                scored.Add((r["month"]!.ToString(), key, R(sc, 0)!.Value, detail));
            }
        }
        if (scored.Count < MinScoredMonths)
            return new JsonObject { ["available"] = false, ["reason"] = $"Needs at least {MinScoredMonths} months that have the same month a year earlier (13+ months of data)." };
        double cur = scored[^1].Score;
        double avg3 = Py.Mean(scored.Skip(Math.Max(0, scored.Count - 3)).Select(s => s.Score));
        string status = avg3 >= WatchLevel ? "Good" : avg3 >= ServiceLevel ? "Watch" : "Service recommended";
        var xs = scored.Select(s => (double)Ord(s.Key)).ToList(); var ys = scored.Select(s => s.Score).ToList();
        double pval = ys.Count >= 3 ? MannKendall(ys).P : 1.0;
        var (slope, icpt) = TheilSen(xs, ys);
        bool sig = pval < PSignificant && slope != 0;
        JsonObject? proj = null;
        if (sig && slope < 0)
        {
            double now = icpt + slope * xs[^1];
            if (now <= ServiceLevel) proj = new JsonObject { ["already"] = true, ["text"] = $"already at or below the service level ({ServiceLevel})" };
            else
            {
                int months = (int)Math.Ceiling((now - ServiceLevel) / -slope);
                string when = MonthOf((int)xs[^1] + months);
                proj = new JsonObject { ["already"] = false, ["months"] = months, ["month"] = when, ["text"] = $"at this rate it reaches the service level ({ServiceLevel}) around {when}" };
            }
        }
        var lost3 = new Dictionary<string, double>();
        foreach (var s in scored.Skip(Math.Max(0, scored.Count - 3)))
            foreach (var (k, v) in s.Lost) lost3[k] = lost3.GetValueOrDefault(k) + (D(v) ?? 0.0);
        KeyValuePair<string, double>? worst = lost3.Count > 0 ? lost3.Aggregate((a, b) => b.Value > a.Value ? b : a) : null;
        var label = ScoreParts.ToDictionary(p => p.Key, p => p.Label);
        return new JsonObject
        {
            ["available"] = true, ["current"] = cur, ["current_month"] = scored[^1].Month, ["status"] = status,
            ["average_last_3"] = J(R(avg3, 0)),
            ["monthly"] = new JsonArray(scored.Select(s => (JsonNode)new JsonObject { ["month"] = s.Month, ["score"] = s.Score, ["points_lost"] = s.Lost.DeepClone() }).ToArray()),
            ["slope_per_month"] = J(R(slope, 2)), ["p_value"] = J(R(pval, 4)),
            ["direction"] = sig && slope < 0 ? "falling" : sig && slope > 0 ? "rising" : "no clear trend",
            ["projection"] = proj, ["main_cause"] = worst is { } wv && wv.Value != 0 ? label.GetValueOrDefault(wv.Key) : null,
            ["levels"] = new JsonObject { ["watch"] = WatchLevel, ["service"] = ServiceLevel },
            ["status_rule"] = $"from the average of the last 3 months: {WatchLevel}+ good, {ServiceLevel}-{WatchLevel - 1} watch, below {ServiceLevel} service recommended",
            ["rule"] = "100 = as healthy as the same month a year earlier; points off when a measure is worse: recovery " +
                       "time 40, recovery rate 20, cycles 15, days not recovered by noon 15, unusual readings for the time 10 " +
                       "(all points off at twice the earlier level, or 50 more percentage points of days not recovered)",
        };
    }

    /// <summary>compute_health(d, rows, interval, daily, units)</summary>
    public static JsonObject Compute(TrendData d, List<JsonObject> rows, double interval, bool daily, string units = "")
    {
        double step = TypicalStep(d.V);
        var res = new JsonObject
        {
            ["available"] = true, ["typical_step"] = J(R(step, 4)), ["daily_data"] = daily,
            ["recovery"] = new JsonObject { ["available"] = false }, ["cycles"] = new JsonObject { ["available"] = false },
        };
        var byk = rows.ToDictionary(r => r["key"]!.ToString());
        if (!daily && interval > 0 && interval <= 60 && step > 0)
        {
            var rec = RecoveryDays(d, step);
            if (rec.Count >= 10)
            {
                foreach (var g in rec.GroupBy(r => MonthKey(r.Day.Year, r.Day.Month)).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    if (!byk.TryGetValue(g.Key, out var row)) continue;
                    var mins = g.Select(r => r.Minutes).ToList();
                    row["recovery_min"] = mins.Any(double.IsFinite) ? J(R(Py.Median(mins), 0)) : null;
                    row["not_recovered_pct"] = J(R(100 * (mins.Count(double.IsNaN) / (double)mins.Count), 1));
                    row["setback_depth"] = J(R(Py.Median(g.Select(r => r.Depth)), 2));
                    row["recovery_rate"] = g.Any(r => double.IsFinite(r.Rate)) ? J(R(Py.Median(g.Select(r => r.Rate)), 2)) : null;
                }
                var maxDay = rec.Max(r => r.Day);
                var last30 = rec.Where(r => r.Day > maxDay.AddDays(-30)).ToList();
                var starts = rec.Where(r => r.Start is not null).GroupBy(r => r.Start!).ToList();
                string? typical = starts.Count > 0 ? starts.OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key : null;
                res["recovery"] = new JsonObject
                {
                    ["available"] = true, ["days"] = rec.Count,
                    ["median_min"] = J(R(Py.Median(rec.Select(r => r.Minutes)), 0)),
                    ["not_recovered_pct"] = J(R(100 * (rec.Count(r => double.IsNaN(r.Minutes)) / (double)rec.Count), 1)),
                    ["last_30_days_median_min"] = J(R(Py.Median(last30.Select(r => r.Minutes)), 0)),
                    ["median_depth"] = J(R(Py.Median(rec.Select(r => r.Depth)), 2)), ["median_rate_per_h"] = J(R(Py.Median(rec.Select(r => r.Rate)), 2)),
                    ["last_30_days_not_recovered_pct"] = last30.Count > 0 ? J(R(100 * (last30.Count(r => double.IsNaN(r.Minutes)) / (double)last30.Count), 1)) : null,
                    ["typical_start"] = typical,
                    ["heating_days"] = rec.Count(r => r.Direction == "up"), ["cooling_days"] = rec.Count(r => r.Direction == "down"),
                    ["rule"] = "night level 01:00-05:59, occupied level 12:00-17:59; from 20% to 80% of the way, 03:00-12:00",
                };
            }
            else res["recovery"] = new JsonObject { ["available"] = false, ["reason"] = "No clear daily schedule (night and occupied levels too close)." };
            var turns = CycleTurns(d.V, CycleSteps * step);
            foreach (var g in Enumerable.Range(0, d.Count).GroupBy(i => MonthKey(d.Ts[i].Year, d.Ts[i].Month)))
                if (byk.TryGetValue(g.Key, out var row))
                    row["cycles_per_day"] = J(R(g.Count(i => turns[i]) / 2.0 / Math.Max(g.Select(i => d.Ts[i].Date).Distinct().Count(), 1), 1));
            int days = d.Ts.Select(t => t.Date).Distinct().Count();
            res["cycles"] = new JsonObject
            {
                ["available"] = true, ["threshold"] = J(R(CycleSteps * step, 4)),
                ["per_day_overall"] = J(R(turns.Count(t => t) / 2.0 / Math.Max(days, 1), 1)),
                ["rule"] = $"direction changes after a move of at least {CycleSteps} typical steps; 2 changes = 1 cycle",
            };
        }
        var tests = TrendTests(rows, units);
        res["trend_tests"] = new JsonArray(tests.Select(t => (JsonNode)t).ToArray());
        res["tested"] = tests.Count;
        res["health_score"] = !daily ? HealthScore(rows) : new JsonObject { ["available"] = false, ["reason"] = "Daily data has no equipment measures." };
        res["signals"] = new JsonArray(HealthSignals(res, tests, units).Select(s => (JsonNode)s).ToArray());
        return res;
    }

    static List<JsonObject> HealthSignals(JsonObject res, List<JsonObject> tests, string units)
    {
        var outL = new List<JsonObject>();
        var extra = new Dictionary<string, string>
        {
            ["recovery_min"] = " Longer recovery can mean lost heating or cooling capacity, dirty coils or filters, or a later start - a hypothesis to check.",
            ["not_recovered_pct"] = " The space is reaching its occupied level later - check capacity, the start time and the setback depth.",
            ["cycles_per_day"] = " More cycling can mean short cycling or control-loop hunting - check the controller tuning and the equipment.",
            ["recovery_rate"] = " A slower recovery rate can mean lost heating or cooling capacity - check coils, filters, airflow and staging.",
        };
        foreach (var t in tests)
        {
            if (!t["worsening"]!.GetValue<bool>()) continue;
            string measure = t["measure"]!.ToString();
            string txt = $"{char.ToUpperInvariant(measure[0]) + measure[1..]} is {t["direction"]}: about {Fmt(Math.Abs(D(t["slope_per_month"])!.Value), t["unit"]!.ToString())} per month " +
                         $"over {t["months"]} months ({t["first"]} to {t["last"]}; Mann-Kendall p = {Fixed(D(t["p_value"])!.Value, 3, false)}).";
            if (t["projection"] is JsonObject pr)
            {
                string pt = pr["text"]!.ToString();
                txt += pr["already"]!.GetValue<bool>() ? $" It is {pt}." : $" {char.ToUpperInvariant(pt[0]) + pt[1..]}.";
            }
            txt += extra.GetValueOrDefault(t["key"]!.ToString(), "");
            outL.Add(new JsonObject { ["priority"] = t["priority"]!.ToString(), ["title"] = $"Trend: {measure}", ["text"] = txt, ["source"] = "health" });
        }
        var byk = tests.ToDictionary(t => t["key"]!.ToString());
        byk.TryGetValue("recovery_min", out var rt); byk.TryGetValue("recovery_rate", out var rr); byk.TryGetValue("setback_depth", out var sd);
        if (rt is not null && rt["worsening"]!.GetValue<bool>())
        {
            string why = rr is not null && rr["worsening"]!.GetValue<bool>()
                ? "The recovery rate is also falling, so the equipment is recovering more slowly - lost capacity is the more likely cause."
                : sd is not null && sd["direction"]!.ToString() == "rising"
                    ? "The setback is also deeper while the recovery rate holds, so a schedule or setpoint change is the more likely cause."
                    : "The recovery rate has no clear trend, so check the start time and setback first, then capacity.";
            foreach (var o in outL) if (o["title"]!.ToString() == "Trend: morning recovery time") o["text"] = o["text"] + " " + why;
        }
        if (res["health_score"] is JsonObject hs && hs["available"]!.GetValue<bool>())
        {
            double avg3 = D(hs["average_last_3"])!.Value;
            var proj = hs["projection"] as JsonObject;
            if (avg3 < ServiceLevel || proj is not null)
            {
                string txt = $"Health score {G(avg3)}/100 over the last 3 months against the same months a year earlier " +
                             $"({hs["status"]!.ToString().ToLowerInvariant()}; {hs["current_month"]}: {G(D(hs["current"])!.Value)}";
                txt += hs["main_cause"] is not null ? $"; main cause: {hs["main_cause"]})." : ").";
                if (proj is not null) txt += $" Falling about {G(Math.Abs(D(hs["slope_per_month"])!.Value))} points a month - {proj["text"]}.";
                int months = proj?["months"]?.GetValue<int>() ?? 99;
                outL.Add(new JsonObject
                {
                    ["priority"] = avg3 < ServiceLevel || months <= 6 ? "High" : "Medium", ["title"] = "Equipment health score",
                    ["text"] = txt, ["source"] = "health",
                });
            }
        }
        if (res["recovery"] is JsonObject rec && rec["available"]!.GetValue<bool>() && D(rec["last_30_days_not_recovered_pct"]) is { } lp && lp >= 20)
            outL.Add(new JsonObject
            {
                ["priority"] = lp >= 40 ? "High" : "Medium", ["title"] = "Late recovery",
                ["text"] = $"In the last 30 days the space did not get 80% of the way to its occupied level by noon on {Fmt(lp, "%")} " +
                           "of the scheduled days - check capacity, the start time and the setback depth.",
                ["source"] = "health",
            });
        return outL;
    }
}
