using System.Globalization;
using System.Text.RegularExpressions;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Facts;

/// <summary>
/// Port of results_facts.py: the facts an AI report / answer is written from. Everything is
/// deterministic; the AI only writes wording around these numbers.
///   Extremes   - readings far from what is typical for that hour of the day
///   Changes    - unusual speed / size of changes between readings
///   Volatility - unusual instability (variability, direction reversals)
/// plus data gaps, the engine's own flags and the outside temperature (when the file has one).
/// The result is a JSON-ready dictionary with the same keys as the Python version.
/// </summary>
public static partial class ResultsFacts
{
    public const double TransitionShare = 0.10;
    public const int MinRunMinutes = 60;
    public const int MaxAbnormalities = 5;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed class FactsException(string message) : Exception(message);

    static object? R(double x, int n = 2) => double.IsFinite(x) ? Py.RoundPy(x, n) : null;   // Python round()
    static string Ts(DateTime t) => t.ToString("yyyy-MM-dd HH:mm", Inv);

    static string Dur(double minutes)
    {
        long m = Py.RoundInt(minutes);
        long h = m / 60, mm = m % 60;
        if (h != 0 && mm != 0) return $"{h} h {mm} min";
        return h != 0 ? $"{h} h" : $"{mm} min";
    }

    [GeneratedRegex(@"\[([^\]]+)\]")] private static partial Regex UnitRx();

    public static string UnitsFromText(string? text)
    {
        var m = UnitRx().Match(text ?? "");
        string unit = (m.Success ? m.Groups[1].Value : "").Trim().ToLowerInvariant();
        return unit switch { "fahrenheit" or "f" => "°F", "celsius" or "c" => "°C", _ => m.Success ? m.Groups[1].Value : "" };
    }

    sealed class Row
    {
        public DateTime T; public double V; public bool Extreme, Abnormal, Material; public string State = "Normal";
        public double Ma = double.NaN, Sd = double.NaN, Up = double.NaN; public string? DayNight; public double Outside = double.NaN;
        public int Hour => T.Hour;
        public int Series;
    }

    /// <summary>compute_facts(df, location, units, source_name) for an analysis table.</summary>
    public static Dictionary<string, object?> Compute(AnalysisTable table, IReadOnlyList<object?>? dayNight = null,
                                                      string location = "", string units = "", string sourceName = "")
    {
        if (table.Timestamp.Times is null) throw new FactsException("The results need date/time readings to write a report.");
        var rows = new List<Row>();
        var seriesOfRow = SeriesIndex(table);
        for (int i = 0; i < table.Count; i++)
        {
            if (table.Timestamp.Times[i] is not { } t || double.IsNaN(table.Value[i])) continue;
            rows.Add(new Row
            {
                T = t, V = table.Value[i], Extreme = table.ExtremeFlag[i], Abnormal = table.AbnormalChangeFlag[i],
                Material = table.MaterialChangeFlag[i], State = table.State[i] ?? "Normal", Ma = table.MovingAverage[i],
                Sd = table.RollingStdDev[i], Up = table.UpperLimit[i],
                DayNight = dayNight is not null && dayNight.Count == table.Count ? dayNight[i] as string : null,
                Outside = table.Reference is { } rf && rf.Values.Count == table.Count && rf.Values[i] is { } o ? o : double.NaN,
                Series = seriesOfRow[i],
            });
        }
        rows = rows.OrderBy(r => r.T).ToList();   // stable
        if (rows.Count < 24) throw new FactsException("Need at least 24 readings with a time and a value to write a report.");
        bool hasDn = dayNight is not null && dayNight.Count == table.Count;
        int n = rows.Count;
        var v = rows.Select(r => r.V).ToArray();
        var stepMin = new double[n];
        stepMin[0] = double.NaN;
        for (int i = 1; i < n; i++) stepMin[i] = (rows[i].T - rows[i - 1].T).TotalSeconds / 60;
        double interval = Py.Median(stepMin);
        int perDay = interval > 0 ? Math.Max(1, (int)Py.RoundInt(24 * 60 / interval)) : 96;

        // ---- data gaps
        double gapLimit = Math.Max(60.0, 4 * interval);
        var gaps = new List<object>();
        var afterGap = new HashSet<int>();
        for (int i = 1; i < n; i++)
            if (stepMin[i] > gapLimit)
            {
                afterGap.Add(i);
                gaps.Add(new Dictionary<string, object?>
                {
                    ["start"] = Ts(rows[i - 1].T), ["end"] = Ts(rows[i].T), ["minutes"] = R(stepMin[i], 0),
                    ["duration"] = Dur(stepMin[i]), ["missing_readings"] = (int)Py.RoundInt(stepMin[i] / interval) - 1,
                });
            }

        // ---- settings found in the results
        int? window = null;
        var maCol = rows.Select(r => r.Ma).ToArray();
        foreach (int w in new[] { 5, 10, 12, 20, 24, 30, 48, 60, 96, 144, 192, 288 })
        {
            var ma = Rolling.Mean(v, w, 2);
            double diff = double.NaN;
            for (int i = 0; i < n; i++)
            {
                double d = Math.Abs(ma[i] - maCol[i]);
                if (!double.IsNaN(d)) diff = double.IsNaN(diff) ? d : Math.Max(diff, d);
            }
            if (!double.IsNaN(diff) && diff < 1e-6) { window = w; break; }
        }
        var kList = rows.Select(r => (r.Up - r.Ma) / r.Sd).Where(double.IsFinite).ToList();
        object? kE = kList.Count > 0 ? R(Py.Median(kList), 2) : null;
        var uniq = v.Select(x => Py.Round(x, 4)).Distinct().OrderBy(x => x).ToArray();
        var steps = new List<double>();
        for (int i = 1; i < uniq.Length; i++) if (uniq[i] - uniq[i - 1] > 1e-6) steps.Add(uniq[i] - uniq[i - 1]);
        double sensorStepRaw = steps.Count > 0 ? Py.Median(steps) : 0.0;
        double sensorStep = Py.RoundPy(sensorStepRaw, 2);

        // ---- typical daily cycle (median by hour of the day)
        var prof = rows.GroupBy(r => r.Hour).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => Py.Median(g.Select(r => r.V)));
        double dailyRange = prof.Count > 0 ? prof.Values.Max() - prof.Values.Min() : 0.0;
        var hourly = prof.Select(kv => new Dictionary<string, object?> { ["hour"] = kv.Key, ["typical"] = R(kv.Value) }).ToList();
        var blocks = new List<object>();
        for (int a = 0; a < 24; a += 4)
        {
            var hrs = Enumerable.Range(a, 4).Where(prof.ContainsKey).ToList();
            if (hrs.Count > 0)
                blocks.Add(new Dictionary<string, object?>
                {
                    ["hours"] = $"{a:00}:00-{a + 3:00}:59",
                    ["typical_min"] = R(hrs.Min(h => prof[h])), ["typical_max"] = R(hrs.Max(h => prof[h])),
                });
        }
        var hoursSorted = prof.Keys.OrderBy(h => h).ToList();
        var moves = new Dictionary<int, double>();
        for (int k = 0; k < hoursSorted.Count; k++)
            moves[hoursSorted[k]] = k == 0 ? 0 : Math.Abs(prof[hoursSorted[k]] - prof[hoursSorted[k - 1]]);
        var transition = hoursSorted.Where(h => moves.GetValueOrDefault(h, 0) > TransitionShare * dailyRange
                                                || moves.GetValueOrDefault((h + 1) % 24, 0) > TransitionShare * dailyRange)
                                    .OrderBy(h => h).ToList();
        var byDate = Enumerable.Range(0, n).GroupBy(i => rows[i].T.Date).OrderBy(g => g.Key).ToList();
        var amp = byDate.ToDictionary(g => g.Key, g => g.Max(i => rows[i].V) - g.Min(i => rows[i].V));
        var fullDays = byDate.Where(g => g.Count() >= 0.8 * perDay).Select(g => g.Key).ToList();
        var ampFull = fullDays.Count > 0 ? fullDays.Select(d => amp[d]).ToList() : amp.Values.ToList();

        // ---- extremes: deviation from typical for the hour
        var typical = rows.Select(r => prof[r.Hour]).ToArray();
        var dev = rows.Select((r, i) => r.V - typical[i]).ToArray();
        double devMed = Py.Median(dev);
        double mad = Py.Median(dev.Select(d => Math.Abs(d - devMed))) * 1.4826;
        double threshold = new[] { 3 * mad, 4 * sensorStep, 0.05 * dailyRange, 1e-9 }.Max();
        var flag = dev.Select(d => Math.Abs(d) > threshold).ToArray();
        var runs = new List<int[]>();
        int runStart = -1;
        for (int i = 0; i < n; i++)
        {
            bool newRun = i == 0 || flag[i] != flag[i - 1] || Math.Sign(dev[i]) != Math.Sign(dev[i - 1]);
            if (newRun && runStart >= 0) { runs.Add([runStart, i - 1]); runStart = -1; }
            if (flag[i] && runStart < 0) runStart = i;
            if (!flag[i] && runStart >= 0) { runs.Add([runStart, i - 1]); runStart = -1; }
        }
        if (runStart >= 0) runs.Add([runStart, n - 1]);
        var merged = new List<int[]>();
        foreach (var r in runs)
        {
            if (merged.Count > 0 && (afterGap.Contains(r[0]) || r[0] - merged[^1][1] <= 2)
                && Math.Sign(dev[r[0]]) == Math.Sign(dev[merged[^1][1]]))
                merged[^1][1] = r[1];
            else merged.Add([r[0], r[1]]);
        }
        var abn = new List<Dictionary<string, object?>>();
        foreach (var r in merged)
        {
            int a = r[0], b = r[1];
            double minutes = (rows[b].T - rows[a].T).TotalSeconds / 60 + interval;
            if (minutes < MinRunMinutes) continue;
            int pk = a;
            for (int i = a; i <= b; i++) if (Math.Abs(dev[i]) > Math.Abs(dev[pk])) pk = i;
            bool spansGap = afterGap.Any(g => a < g && g <= b);
            string? dn = null;
            if (hasDn)
            {
                var modes = rows.Skip(a).Take(b - a + 1).Where(x => x.DayNight is not null).GroupBy(x => x.DayNight!)
                                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
                dn = modes.Count > 0 ? modes[0].Key : null;
            }
            var sub = Enumerable.Range(a, b - a + 1).ToList();
            abn.Add(new Dictionary<string, object?>
            {
                ["start"] = Ts(rows[a].T), ["end"] = Ts(rows[b].T), ["minutes"] = R(minutes, 0), ["duration"] = Dur(minutes),
                ["direction"] = dev[pk] < 0 ? "below" : "above", ["peak_time"] = Ts(rows[pk].T), ["observed"] = R(v[pk]),
                ["typical_at_peak"] = R(typical[pk]), ["peak_deviation"] = R(dev[pk]),
                ["typical_range"] = $"{Num(R(sub.Min(i => typical[i])))}-{Num(R(sub.Max(i => typical[i])))}",
                ["observed_range"] = $"{Num(R(sub.Min(i => v[i])))}-{Num(R(sub.Max(i => v[i])))}",
                ["readings"] = b - a + 1, ["spans_data_gap"] = spansGap, ["weekday"] = rows[a].T.DayOfWeek.ToString(),
                ["day_night"] = dn, ["status"] = b == n - 1 ? "Continuing" : "Resolved",
                ["score"] = R(Math.Abs(dev[pk]) * Math.Max(minutes, 1) / 60, 2),
            });
        }
        abn = abn.OrderByDescending(x => (double)x["score"]!).ToList();
        var abnormalities = abn.Take(MaxAbnormalities).ToList();
        var minor = abn.Skip(MaxAbnormalities).ToList();
        if (abnormalities.Count > 0)
        {
            double top = (double)abnormalities[0]["score"]!;
            minor = abnormalities.Where(x => (double)x["score"]! < 0.25 * top).Concat(minor).ToList();
            abnormalities = abnormalities.Where(x => (double)x["score"]! >= 0.25 * top).ToList();
        }
        minor = minor.OrderBy(x => (string)x["start"]!, StringComparer.Ordinal).ToList();

        // ---- the engine's own flags
        var nonNormal = rows.Select(r => r.State != "Normal").ToArray();
        int events = Enumerable.Range(0, n).Count(i => nonNormal[i] && (i == 0 || !nonNormal[i - 1]));
        var ext = rows.Where(r => r.Extreme).ToList();
        int lowVar = sensorStep != 0 ? rows.Count(r => r.Extreme && r.Sd < sensorStep) : 0;
        var states = rows.GroupBy(r => r.State).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => (object?)g.Count());
        var flags = new Dictionary<string, object?>
        {
            ["states"] = states, ["extreme_readings"] = ext.Count, ["non_normal_readings"] = nonNormal.Count(x => x),
            ["non_normal_share_pct"] = R(100.0 * nonNormal.Count(x => x) / n, 1), ["events"] = events,
            ["extreme_in_transition_hours"] = ext.Count(r => transition.Contains(r.Hour)),
            ["extreme_in_transition_pct"] = ext.Count > 0 ? R(100.0 * ext.Count(r => transition.Contains(r.Hour)) / ext.Count, 0) : 0,
            ["extreme_with_tiny_variability"] = lowVar,
            ["abnormal_change_readings"] = rows.Count(r => r.Abnormal),
            ["material_change_readings"] = rows.Count(r => r.Material),
        };

        // ---- the engine again with a daily window, for comparison
        List<object>? comparison = null;
        if (table.SeriesGroups is null || table.SeriesGroups.Count < 2)
        {
            try
            {
                comparison = [];
                var ts = TimeAxis.FromTimes(rows.Select(r => (DateTime?)r.T).ToArray());
                foreach (int w in new[] { window ?? 20, perDay }.Where(w => w > 0).Distinct().Order())
                {
                    var res = ExtremeChangeEngine.RunAnalysis(ts, v, new ExtremeParams { Window = w },
                                                              new ChangeParams { RocBaselineWindow = w }, new MaterialityWeights());
                    var nn = res.Table.State.Select(s => s != "Normal").ToArray();
                    comparison.Add(new Dictionary<string, object?>
                    {
                        ["window"] = w, ["hours"] = R(w * interval / 60, 1),
                        ["extreme_readings"] = res.Table.ExtremeFlag.Count(f => f), ["non_normal_readings"] = nn.Count(x => x),
                        ["events"] = Enumerable.Range(0, nn.Length).Count(i => nn[i] && (i == 0 || !nn[i - 1])),
                    });
                }
            }
            catch (Exception) { comparison = null; }
        }

        // ---- changes
        var step = new double[n];
        step[0] = double.NaN;
        for (int i = 1; i < n; i++) step[i] = v[i] - v[i - 1];
        var realIdx = Enumerable.Range(0, n).Where(i => !afterGap.Contains(i) && !double.IsNaN(step[i])).ToList();
        var real = realIdx.Select(i => step[i]).ToList();
        var big = realIdx.OrderByDescending(i => Math.Abs(step[i])).Take(3).ToList();
        var ac = Enumerable.Range(0, n).Where(i => rows[i].Abnormal).ToList();
        var changes = new Dictionary<string, object?>
        {
            ["typical_fastest_drop"] = R(Py.Quantile(real, 0.01)), ["typical_fastest_rise"] = R(Py.Quantile(real, 0.99)),
            ["largest_steps"] = big.Select(i => new Dictionary<string, object?> { ["time"] = Ts(rows[i].T), ["change"] = R(step[i]), ["hour"] = rows[i].Hour }).ToList(),
            ["gap_spanning_steps"] = afterGap.Order().Select(i => new Dictionary<string, object?> { ["time"] = Ts(rows[i].T), ["change"] = R(step[i]) }).ToList(),
            ["abnormal_change_top_hours"] = ac.GroupBy(i => rows[i].Hour).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key).ToList(),
            ["abnormal_change_in_transition_pct"] = ac.Count > 0 ? R(100.0 * ac.Count(i => transition.Contains(rows[i].Hour)) / ac.Count, 0) : 0,
            ["abnormal_change_day"] = hasDn ? ac.Count(i => rows[i].DayNight == "Day") : null,
            ["abnormal_change_night"] = hasDn ? ac.Count(i => rows[i].DayNight == "Night") : null,
        };

        // ---- volatility
        var vol = byDate.Select(g =>
        {
            var idx = g.ToList();
            return (Date: g.Key, StepStd: Py.Std(idx.Select(i => step[i])), Rev: Reversals(idx.Select(i => rows[i].V).ToList()), N: idx.Count);
        }).ToList();
        var vfull = vol.Any(x => x.N >= 0.8 * perDay) ? vol.Where(x => x.N >= 0.8 * perDay).ToList() : vol;
        var revPer100 = vfull.Select(x => 100.0 * x.Rev / x.N).ToList();
        double medRev = Py.Median(revPer100);
        int half = vfull.Count / 2;
        var volatility = new Dictionary<string, object?>
        {
            ["daily_step_std_min"] = R(vfull.Select(x => x.StepStd).Where(d => !double.IsNaN(d)).DefaultIfEmpty(double.NaN).Min()),
            ["daily_step_std_max"] = R(vfull.Select(x => x.StepStd).Where(d => !double.IsNaN(d)).DefaultIfEmpty(double.NaN).Max()),
            ["first_half_step_std"] = half > 0 ? R(Py.Mean(vfull.Take(half).Select(x => x.StepStd))) : null,
            ["second_half_step_std"] = half > 0 ? R(Py.Mean(vfull.Skip(half).Select(x => x.StepStd))) : null,
            ["typical_reversals_per_100"] = R(medRev, 1),
            ["unstable_days"] = vfull.Where(x => 100.0 * x.Rev / x.N > 1.5 * medRev)
                                     .Select(x => new Dictionary<string, object?> { ["date"] = x.Date.ToString("yyyy-MM-dd", Inv), ["reversals_per_100"] = R(100.0 * x.Rev / x.N, 1) }).ToList(),
        };
        if (hasDn)
        {
            volatility["day_step_std"] = R(Py.Std(Enumerable.Range(0, n).Where(i => rows[i].DayNight == "Day").Select(i => step[i])));
            volatility["night_step_std"] = R(Py.Std(Enumerable.Range(0, n).Where(i => rows[i].DayNight == "Night").Select(i => step[i])));
        }
        var dnCounts = hasDn
            ? rows.Where(r => r.DayNight is not null).GroupBy(r => r.DayNight!).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => (object?)g.Count())
            : new Dictionary<string, object?>();

        Dictionary<string, object?>? outside = null;
        try { outside = OutsideFacts(rows, table, abnormalities, hasDn); } catch (Exception) { outside = null; }

        return new Dictionary<string, object?>
        {
            ["location"] = string.IsNullOrEmpty(location) ? "Sensor" : location, ["units"] = units, ["source_name"] = sourceName,
            ["period_start"] = Ts(rows[0].T), ["period_end"] = Ts(rows[^1].T), ["readings"] = n,
            ["interval_minutes"] = R(interval, 1), ["readings_per_day"] = perDay, ["day_night_counts"] = dnCounts,
            ["value_min"] = R(v.Min()), ["value_max"] = R(v.Max()), ["value_mean"] = R(Py.Mean(v)),
            ["settings_in_file"] = new Dictionary<string, object?>
            {
                ["window"] = window, ["window_hours"] = window is { } ww ? R(ww * interval / 60, 1) : null, ["k_e"] = kE,
            },
            ["sensor_step"] = sensorStep,
            ["daily_cycle"] = new Dictionary<string, object?>
            {
                ["hourly"] = hourly, ["blocks"] = blocks, ["daily_range_typical"] = R(dailyRange),
                ["daily_swing_min"] = R(ampFull.Min()), ["daily_swing_max"] = R(ampFull.Max()), ["transition_hours"] = transition,
            },
            ["deviation_threshold"] = R(threshold),
            ["outside_temperature"] = outside,
            ["data_gaps"] = gaps, ["abnormalities"] = abnormalities, ["minor_observations"] = minor.Take(8).ToList(),
            ["engine_flags"] = flags, ["window_comparison"] = comparison,
            ["changes"] = changes, ["volatility"] = volatility,
        };
    }

    static string Num(object? x) => x is double d ? Py.FloatRepr(d) : "None";

    static int Reversals(List<double> s)
    {
        var x = new List<int>();
        for (int i = 1; i < s.Count; i++) { int sg = Math.Sign(s[i] - s[i - 1]); if (sg != 0) x.Add(sg); }
        if (x.Count <= 1) return 0;
        int changes = 1;                                    // the first item differs from its (missing) predecessor
        for (int i = 1; i < x.Count; i++) if (x[i] != x[i - 1]) changes++;
        return changes - 1;
    }

    static int[] SeriesIndex(AnalysisTable t)
    {
        var idx = new int[t.Count];
        if (t.SeriesGroups is { Count: > 1 } groups && groups.Sum(g => g.RowCount) == t.Count)
        {
            int r = 0;
            for (int k = 0; k < groups.Count; k++)
                for (int j = 0; j < groups[k].RowCount; j++) idx[r++] = k;
        }
        return idx;
    }

    static Dictionary<string, object?>? OutsideFacts(List<Row> rows, AnalysisTable table, List<Dictionary<string, object?>> abnormalities, bool hasDn)
    {
        if (table.Reference is null || rows.All(r => double.IsNaN(r.Outside))) return null;
        int n = rows.Count;
        var o = rows.Select(r => r.Outside).ToArray();
        var withO = Enumerable.Range(0, n).Where(i => !double.IsNaN(o[i])).ToList();
        var oh = withO.GroupBy(i => rows[i].Hour).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => Py.Median(g.Select(i => o[i])));
        var outD = new Dictionary<string, object?>
        {
            ["column"] = table.Reference.Label, ["readings_with_value"] = withO.Count, ["readings_total"] = n,
            ["coverage_pct"] = R(100.0 * withO.Count / n, 1),
            ["first_reading"] = Ts(rows[withO[0]].T), ["last_reading"] = Ts(rows[withO[^1]].T),
            ["min"] = R(withO.Min(i => o[i])), ["max"] = R(withO.Max(i => o[i])), ["mean"] = R(Py.Mean(withO.Select(i => o[i]))),
            ["hourly"] = oh.Select(kv => new Dictionary<string, object?> { ["hour"] = kv.Key, ["typical"] = R(kv.Value) }).ToList(),
        };
        var bv = withO.Select(i => rows[i].V).ToArray();
        var bo = withO.Select(i => o[i]).ToArray();
        outD["value_mean_same_readings"] = withO.Count > 0 ? R(Py.Mean(bv)) : null;
        double? corr = withO.Count >= 24 ? Corr(bv, bo) : null;
        outD["correlation_with_value"] = corr is { } c0 ? R(c0, 2) : null;
        double? r2 = corr is { } c1 && double.IsFinite(c1) ? Py.RoundPy(c1, 2) : null;
        outD["relationship"] = r2 is null ? null : Math.Abs(r2.Value) < 0.2 ? "none or very weak" : Math.Abs(r2.Value) < 0.4 ? "weak"
            : Math.Abs(r2.Value) < 0.7 ? "moderate" : "strong";
        if (withO.Count >= 48 && Py.Std(bo) > 0.5)
        {
            double mo = bo.Average(), mv = bv.Average();
            double slope = bo.Zip(bv).Sum(p => (p.First - mo) * (p.Second - mv)) / bo.Sum(x => (x - mo) * (x - mo));
            outD["value_change_per_degree_outside"] = R(slope, 3);
        }
        if (withO.Count >= 2)
        {
            var gap = withO.Select((i, k) => (I: i, G: bo[k] - bv[k])).ToList();
            var gmax = gap.OrderByDescending(x => x.G).First(); var gmin = gap.OrderBy(x => x.G).First();
            outD["gap_mean"] = R(Py.Mean(gap.Select(x => x.G))); outD["gap_max"] = R(gmax.G); outD["gap_min"] = R(gmin.G);
            outD["gap_max_time"] = Ts(rows[gmax.I].T); outD["gap_min_time"] = Ts(rows[gmin.I].T);
            outD["outside_warmer_pct"] = R(100.0 * gap.Count(x => x.G > 0) / gap.Count, 1);
            var hg = gap.GroupBy(x => rows[x.I].Hour).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => Py.Mean(g.Select(x => x.G)));
            outD["gap_by_hour"] = hg.Select(kv => new Dictionary<string, object?> { ["hour"] = kv.Key, ["gap"] = R(kv.Value) }).ToList();
            if (hg.Count >= 6)
            {
                outD["largest_gap_hour"] = hg.OrderByDescending(kv => kv.Value).First().Key;
                outD["smallest_gap_hour"] = hg.OrderBy(kv => kv.Value).First().Key;
            }
            if (hasDn)
            {
                var day = gap.Where(x => rows[x.I].DayNight == "Day").Select(x => x.G).ToList();
                var night = gap.Where(x => rows[x.I].DayNight == "Night").Select(x => x.G).ToList();
                outD["gap_day"] = day.Count > 0 ? R(Py.Mean(day)) : null;
                outD["gap_night"] = night.Count > 0 ? R(Py.Mean(night)) : null;
            }
        }
        if (withO.Count >= 40)
        {
            double hi = Py.Quantile(bo, 0.75), lo = Py.Quantile(bo, 0.25);
            var ex = withO.Select(i => rows[i].Extreme).ToArray();
            double Pct(IEnumerable<bool> f) { var l = f.ToList(); return l.Count == 0 ? double.NaN : 100.0 * l.Count(x => x) / l.Count; }
            outD["extreme_pct_all"] = R(Pct(ex), 1);
            outD["extreme_pct_when_outside_hottest_quarter"] = R(Pct(ex.Where((_, k) => bo[k] >= hi)), 1);
            outD["extreme_pct_when_outside_coolest_quarter"] = R(Pct(ex.Where((_, k) => bo[k] <= lo)), 1);
            outD["hottest_quarter_from"] = R(hi); outD["coolest_quarter_to"] = R(lo);
        }
        if (table.SeriesGroups is { Count: > 1 } groups)
        {
            outD["per_site"] = groups.Select((g, k) =>
            {
                var mine = rows.Where(r => r.Series == k).ToList();
                int with = mine.Count(r => !double.IsNaN(r.Outside));
                return (object)new Dictionary<string, object?>
                {
                    ["site"] = g.Group.Split(" · ")[0], ["readings"] = mine.Count, ["readings_with_outside"] = with,
                    ["coverage_pct"] = R(100.0 * with / Math.Max(mine.Count, 1), 1),
                };
            }).ToList();
        }
        double allMean = Py.Mean(withO.Select(i => o[i]));
        var during = new List<object>();
        foreach (var a in abnormalities)
        {
            var s = DateTime.Parse((string)a["start"]!, Inv); var e = DateTime.Parse((string)a["end"]!, Inv);
            var ow = Enumerable.Range(0, n).Where(i => rows[i].T >= s && rows[i].T <= e && !double.IsNaN(o[i])).Select(i => o[i]).ToList();
            if (ow.Count > 0)
                during.Add(new Dictionary<string, object?>
                {
                    ["start"] = a["start"], ["end"] = a["end"], ["direction"] = a["direction"],
                    ["outside_mean"] = R(Py.Mean(ow)), ["outside_vs_period_mean"] = R(Py.Mean(ow) - allMean),
                });
        }
        outD["abnormalities_with_outside"] = during;
        return outD;
    }

    static double Corr(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { double x = a[i] - ma, y = b[i] - mb; sab += x * y; saa += x * x; sbb += y * y; }
        return sab / Math.Sqrt(saa * sbb);
    }
}
