using System.Globalization;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Reports.Ooxml;

namespace TitaniumAnalytics.Reports;

/// <summary>
/// due_diligence.py - "Due diligence report": proves the analysis is right and says how far the results can be trusted.
///   1. Calculation checks: every result column is recalculated here with separate code written from the framework
///      rules (it does not call the analysis engine) and compared value by value with the engine.
///   2. Data quality checks: zero runs, flat readings, time gaps, duplicate times, negative values and limits,
///      and whether the reading interval suits the hour-of-day parts of the AI report.
///   3. Findings with priority, recommendations and a conclusion, as a Word document.
/// </summary>
public static class DueDiligence
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const string GREEN = "E6F4EA", YELLOW = "FEF7E0", RED = "FCE8E6", GREY = "F1F3F4";
    public static readonly Dictionary<string, string> PriorityFill = new() { ["High"] = RED, ["Medium"] = YELLOW, ["Low"] = GREY };
    const double FlatRel = 1e-7;

    public sealed record Check(string Area, string Name, string Detail, bool Ok, string Note = "");
    public sealed record Finding(string Priority, string Title, List<string> Lines);

    public sealed class Summary
    {
        public bool CalculationsOk; public bool DataOk; public int Checks; public int Differences; public int Findings; public int HighFindings;
        public List<(string Priority, string Title)> FindingsList = [];
        public string Conclusion = "";

        public Dictionary<string, object?> ToJson() => new()
        {
            ["calculations_ok"] = CalculationsOk, ["data_ok"] = DataOk, ["checks"] = Checks, ["differences"] = Differences,
            ["findings"] = Findings, ["high_findings"] = HighFindings,
            ["findings_list"] = FindingsList.Select(f => new Dictionary<string, object?> { ["priority"] = f.Priority, ["title"] = f.Title }).ToList(),
            ["conclusion"] = Conclusion,
        };
    }

    // =============================================================== recalculation
    /// <summary>The recalculated columns (positions = readings kept).</summary>
    public sealed class Mine
    {
        public double[] Value = [], Ma = [], Sd = [], Up = [], Lo = [], Z = [], Mz = [], Roc = [], Rm = [], Rs = [], Rz = [], Freq = [], Score = [];
        public bool[] Flag = [], Ab = [], MatChange = [], MatExtreme = [], Confirmed = [];
        public string[] Dir = [], State = [];
        public int[] Count = [];
        public int N => Value.Length;
    }

    /// <summary>fn over the last w values (NaN ignored, at least 2 values) - a trailing window with min_periods=2.</summary>
    static double[] Roll(double[] a, int w, Func<double[], double> fn)
    {
        var outp = new double[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            var win = a.Skip(Math.Max(0, i - w + 1)).Take(i - Math.Max(0, i - w + 1) + 1).Where(double.IsFinite).ToArray();
            outp[i] = win.Length >= 2 ? fn(win) : double.NaN;
        }
        return outp;
    }

    static double MedianOf(double[] v) { var c = (double[])v.Clone(); return Py.MedianInPlace(c, c.Length); }
    static double Std1(double[] v) { double m = v.Average(); return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Length - 1)); }

    /// <summary>The rolling mean / standard deviation with the standard (pandas) routines, as the engine uses them.</summary>
    static double[] PdRoll(double[] x, int w, string how) => how == "mean" ? Rolling.Mean(x, w, 2) : Rolling.Std(x, w, 2);

    /// <summary>Same-time baseline recalculated independently (binary search for the reading nearest to t - k weeks,
    /// then a loop over the time window for the spread) - a different algorithm from the engine's.</summary>
    static (double[], double[], double[], double[], double[]) SameTime(double[] x, DateTime?[] times, ExtremeParams p)
    {
        int n = x.Length;
        var bad = times.Select(t => t is null).ToArray();
        var tn = times.Select(t => t is { } v ? v.Ticks * 100.0 : double.PositiveInfinity).ToArray();   // ns
        var order = Enumerable.Range(0, n).OrderBy(i => tn[i]).ToArray();
        var good = order.Where(i => !bad[i]).ToArray();
        var st = good.Select(i => tn[i]).ToArray();
        var d = new List<double>();
        for (int i = 1; i < st.Length; i++) { double v = (st[i] - st[i - 1]) / 6e10; if (v > 0) d.Add(v); }
        double step = d.Count > 0 ? Py.Median(d) : 1440.0;
        double tol = Math.Max(step / 2.0, 0.5) * 6e10;
        var fin = good.Where(i => double.IsFinite(x[i])).ToArray();
        var rt = fin.Select(i => tn[i]).ToArray();
        var rv = fin.Select(i => x[i]).ToArray();
        double week = 7 * 86400e9;
        int weeks = Math.Max(p.SameTimeWeeks, 1);
        var centre = Enumerable.Repeat(double.NaN, n).ToArray();
        for (int i = 0; i < n; i++)
        {
            if (bad[i]) continue;
            var vals = new List<double>();
            for (int k = 1; k <= weeks; k++)
            {
                double target = tn[i] - k * week;
                int j = LowerBound(rt, target);
                (double Dist, int C)? best = null;
                foreach (int c in new[] { j - 1, j })
                    if (c >= 0 && c < rt.Length)
                    {
                        double dist = Math.Abs(rt[c] - target);
                        if (dist <= tol && (best is null || dist < best.Value.Dist)) best = (dist, c);
                    }
                if (best is { } b) vals.Add(rv[b.C]);
            }
            if (vals.Count >= 2) centre[i] = Py.Median(vals);
        }
        var resid = x.Select((v, i) => Math.Abs(v - centre[i])).ToArray();
        double span = p.SameTimeSpreadDays * 86400e9;
        int minp = (int)Math.Max(3, Py.RoundInt(step > 0 ? 1440.0 / step : 1));
        var spread = Enumerable.Repeat(double.NaN, n).ToArray();
        var rs = good.Select(i => resid[i]).ToArray();
        for (int pos = 0; pos < good.Length; pos++)
        {
            int a = UpperBound(st, st[pos] - span);
            var win = rs[a..(pos + 1)].Where(double.IsFinite).ToArray();
            if (win.Length >= minp) spread[good[pos]] = 1.4826 * MedianOf(win);
        }
        var safe = spread.Select(s => s == 0 ? double.NaN : s).ToArray();
        var z = x.Select((v, i) => (v - centre[i]) / safe[i]).ToArray();
        return (centre, spread, centre.Select((c, i) => c + p.KE * safe[i]).ToArray(), centre.Select((c, i) => c - p.KE * safe[i]).ToArray(), z);
    }

    static int LowerBound(double[] a, double v) { int lo = 0, hi = a.Length; while (lo < hi) { int m = (lo + hi) / 2; if (a[m] < v) lo = m + 1; else hi = m; } return lo; }
    static int UpperBound(double[] a, double v) { int lo = 0, hi = a.Length; while (lo < hi) { int m = (lo + hi) / 2; if (a[m] <= v) lo = m + 1; else hi = m; } return lo; }

    static (double[] Ma, double[] Sd, double[] Up, double[] Lo, double[] Z) Baseline(double[] x, ExtremeParams p, DateTime?[]? times)
    {
        string m = p.BaselineMethod;
        int n = x.Length;
        if (m == "sametime")
            return SameTime(x, times ?? throw new ArgumentException("The same-time baseline needs the reading times."), p);
        if (m is "bollinger" or "ewma")
        {
            var ma = m == "bollinger" ? PdRoll(x, p.Window, "mean") : Rolling.EwmMean(x, p.EwmaAlpha);
            var sd = PdRoll(x, p.Window, "std");
            var z = x.Select((v, i) => (v - ma[i]) / sd[i]).ToArray();
            return (ma, sd, ma.Select((a, i) => a + p.KE * sd[i]).ToArray(), ma.Select((a, i) => a - p.KE * sd[i]).ToArray(), z);
        }
        if (m == "mad")
        {
            var med = Rolling.ExpandingMedian(x, 2);
            var mad = Roll(x, p.Window, v => { double md = MedianOf(v); return MedianOf(v.Select(q => Math.Abs(q - md)).ToArray()); });
            var safe = mad.Select(v => v == 0 ? double.NaN : v).ToArray();
            var z = x.Select((v, i) => 0.6745 * (v - med[i]) / safe[i]).ToArray();
            return (med, mad, med.Select((a, i) => a + p.KE / 0.6745 * safe[i]).ToArray(), med.Select((a, i) => a - p.KE / 0.6745 * safe[i]).ToArray(), z);
        }
        var fin = x.Where(double.IsFinite).ToArray();
        double mean = Py.Mean(fin), sdv = Py.Std(fin, 1), up, lo;
        if (m == "percentile") { up = Py.Quantile(fin, 1 - p.PercentileP); lo = Py.Quantile(fin, p.PercentileP); }
        else if (m == "iqr")
        {
            double q1 = Py.Quantile(fin, 0.25), q3 = Py.Quantile(fin, 0.75);
            up = q3 + p.KIqr * (q3 - q1); lo = q1 - p.KIqr * (q3 - q1);
        }
        else throw new ArgumentException($"Unknown baseline method: {m}");
        var zz = x.Select(v => sdv != 0 ? (v - mean) / sdv : v * 0).ToArray();
        return (Enumerable.Repeat(mean, n).ToArray(), Enumerable.Repeat(sdv, n).ToArray(), Enumerable.Repeat(up, n).ToArray(), Enumerable.Repeat(lo, n).ToArray(), zz);
    }

    static (string[] St, int[] Cnt, double[] Mz) States(double[] z, bool[] flag, ExtremeParams p)
    {
        int n = z.Length;
        var st = new string[n]; var cnt = new int[n]; var mz = Enumerable.Repeat(double.NaN, n).ToArray();
        bool inev = false; int c = 0, outc = 0; var zs = new List<double>();
        double NanMean(List<double> l) { var f = l.Where(v => !double.IsNaN(v)).ToList(); return f.Count == 0 ? double.NaN : f.Average(); }
        for (int i = 0; i < n; i++)
        {
            double zi = z[i];
            bool cont = !double.IsNaN(zi) && Math.Abs(zi) >= p.KP;
            if (!inev)
            {
                if (flag[i]) { inev = true; c = 1; zs = [Math.Abs(zi)]; outc = 0; st[i] = "Extreme triggered"; }
                else { c = 0; st[i] = "Normal"; }
            }
            else if (cont)
            {
                outc = 0; c++; zs.Add(Math.Abs(zi));
                double mm = NanMean(zs);
                st[i] = c >= p.NM && mm >= p.KM ? "Confirmed/Materialized Shift" : c >= p.NP ? "Persistent" : "Extreme/elevated";
            }
            else
            {
                outc++;
                if (outc >= p.NExit) { st[i] = "Persistence ends"; inev = false; c = 0; zs = []; }
                else { c++; zs.Add(Math.Abs(zi)); st[i] = c >= p.NP ? "Persistent" : "Extreme/elevated"; }
            }
            cnt[i] = c;
            if (inev) mz[i] = zs.Count > 0 ? NanMean(zs) : double.NaN;
        }
        return (st, cnt, mz);
    }

    public static Mine Recalculate(double[] values, double[]? gapMinutes, ExtremeParams ext, ChangeParams chg, MaterialityWeights w, DateTime?[]? timestamps)
    {
        var step = gapMinutes ?? Enumerable.Repeat(double.NaN, values.Length).ToArray();
        var keep = Enumerable.Repeat(true, values.Length).ToArray();
        if (ext.MaxGapMinutes > 0 && step.Any(double.IsFinite) && Py.Median(step.Where(double.IsFinite)) < ext.MaxGapMinutes)
            keep = step.Select(s => !((double.IsNaN(s) ? 0 : s) > ext.MaxGapMinutes)).ToArray();
        var x = values.Where((_, i) => keep[i]).ToArray();
        var times = timestamps?.Where((_, i) => keep[i]).ToArray();
        var (ma, sd, up, lo, z) = Baseline(x, ext, times);
        int n = x.Length;
        var flag = ext.BaselineMethod is "percentile" or "iqr"
            ? x.Select((v, i) => v > up[i] || v < lo[i]).ToArray()
            : z.Select(v => (double.IsNaN(v) ? 0 : Math.Abs(v)) >= ext.KE).ToArray();
        var dir = x.Select((v, i) => v > up[i] ? "upper" : v < lo[i] ? "lower" : "none").ToArray();
        var (st, cnt, mz) = States(z, flag, ext);
        int h = chg.RocWindow;
        var roc = Enumerable.Repeat(double.NaN, n).ToArray();
        for (int i = h; i < n; i++) roc[i] = (x[i] - x[i - h]) / h;
        var rm = PdRoll(roc, chg.RocBaselineWindow, "mean");
        var rs = PdRoll(roc, chg.RocBaselineWindow, "std");
        var rz = roc.Select((v, i) => (v - rm[i]) / rs[i]).ToArray();
        var ab = rz.Select(v => (double.IsNaN(v) ? 0 : Math.Abs(v)) >= chg.RocK).ToArray();
        var freq = new double[n];
        for (int i = 0; i < n; i++) { int s = 0; for (int j = Math.Max(0, i - chg.FrequencyWindow + 1); j <= i; j++) if (ab[j]) s++; freq[i] = s; }
        var score = new double[n];
        for (int i = 0; i < n; i++)
        {
            double zsv = Math.Min(Math.Abs(z[i]) / ext.KE, 3) / 3;
            if (double.IsNaN(zsv)) zsv = 0; else if (double.IsPositiveInfinity(zsv)) zsv = double.MaxValue;
            score[i] = Py.Round(w.WMagnitude * zsv + w.WDuration * Math.Min(cnt[i] / (double)ext.NM, 1) + w.WFrequency * Math.Min(freq[i] / Math.Max(ext.NM, 1), 1), 4);
        }
        return new Mine
        {
            Value = x, Ma = ma, Sd = sd, Up = up, Lo = lo, Z = z, Flag = flag, Dir = dir, State = st, Count = cnt, Mz = mz,
            Roc = roc, Rm = rm, Rs = rs, Rz = rz, Ab = ab, Freq = freq,
            MatChange = ab.Select((a, i) => a && freq[i] >= chg.FrequencyMinCount).ToArray(),
            MatExtreme = flag.Select((f, i) => f && cnt[i] >= ext.NP).ToArray(),
            Confirmed = st.Select(s => s == "Confirmed/Materialized Shift").ToArray(), Score = score,
        };
    }

    /// <summary>Values that differ: numbers with a tolerance of 1e-7 relative and 1e-7 of the data's level absolute.</summary>
    static int Differs(double[] a, double[] b, double scale = 1.0)
    {
        double atol = Math.Max(1e-6, FlatRel * scale);
        int bad = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double x = a[i], y = b[i];
            bool same = (double.IsNaN(x) && double.IsNaN(y)) || (x == y) || (double.IsFinite(x) && double.IsFinite(y) && Math.Abs(x - y) <= atol + 1e-7 * Math.Abs(y));
            if (!same) bad++;
        }
        return bad;
    }

    static int Differs<T>(T[] a, T[] b) => a.Zip(b).Count(p => !Equals(p.First, p.Second));

    public static (double Rel, double[]? SdNp) SpreadCrosscheck(double[] x, ExtremeParams ext)
    {
        if (ext.BaselineMethod is not ("bollinger" or "ewma")) return (0.0, null);
        var sdNp = Roll(x, ext.Window, Std1);
        var maNp = Roll(x, ext.Window, v => v.Average());
        var sdPd = PdRoll(x, ext.Window, "std");
        var maPd = PdRoll(x, ext.Window, "mean");
        var fin = x.Where(double.IsFinite).Select(Math.Abs).ToList();
        double scale = fin.Count > 0 ? Math.Max(1.0, Py.Median(fin)) : 1.0;
        double diff = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double d1 = Math.Abs(sdNp[i] - sdPd[i]), d2 = Math.Abs(maNp[i] - maPd[i]);
            if (!double.IsNaN(d1)) diff = Math.Max(diff, d1);
            if (!double.IsNaN(d2)) diff = Math.Max(diff, d2);
        }
        return (diff / scale, sdNp);
    }

    static (int Flat, int Noisy, int Flagged) FlatWindows(double[] x, AnalysisTable table, double[]? sdNp)
    {
        if (sdNp is null) return (0, 0, 0);
        var fin = x.Where(double.IsFinite).Select(Math.Abs).ToList();
        double scale = fin.Count > 0 ? Math.Max(1.0, Py.Median(fin)) : 1.0;
        int flat = 0, noisy = 0, flagged = 0;
        for (int i = 0; i < x.Length && i < table.Count; i++)
        {
            bool f = double.IsFinite(sdNp[i]) && sdNp[i] <= FlatRel * scale;
            if (!f) continue;
            flat++;
            bool fl = table.ExtremeFlag[i];
            if ((double.IsFinite(table.ZScore[i]) && Math.Abs(table.ZScore[i]) > 0) || fl) noisy++;
            if (fl) flagged++;
        }
        return (flat, noisy, flagged);
    }

    static string Fx(double v, int n) => double.IsNaN(v) ? "nan" : double.IsPositiveInfinity(v) ? "inf" : double.IsNegativeInfinity(v) ? "-inf" : v.ToString("F" + n, Inv);
    static string N0(long v) => v.ToString("N0", Inv);

    public static List<Check> CalculationChecks(AnalysisTable t, Mine mine, AnalysisSummary summary, ExtremeParams ext)
    {
        var checks = new List<Check>();
        if (t.Count != mine.N) return [new Check("Readings", "Readings used", $"engine {N0(t.Count)}, recalculation {N0(mine.N)}", false)];
        int n = t.Count;
        var fin = mine.Value.Where(double.IsFinite).Select(Math.Abs).ToList();
        double scale = fin.Count > 0 ? Py.Median(fin) : 1.0;
        void Num(string area, string name, (double[] Eng, double[] Mine, bool Unscaled)[] cols, string detail)
        {
            int bad = cols.Sum(c => Differs(c.Eng, c.Mine, c.Unscaled ? 1.0 : scale));
            checks.Add(new Check(area, name, detail, bad == 0, bad == 0 ? "" : $"{N0(bad)} values differ"));
        }
        void Cat(string area, string name, int bad, string detail) => checks.Add(new Check(area, name, detail, bad == 0, bad == 0 ? "" : $"{N0(bad)} values differ"));
        static string Fl(double v) => Py.FloatRepr(v);

        Num("Readings", "Readings used (after Max time gap)", [(t.Value, mine.Value, false)], $"{N0(n)} readings");
        Num("Extreme", "Baseline: moving average and spread", [(t.MovingAverage, mine.Ma, false), (t.RollingStdDev, mine.Sd, false)],
            ext.BaselineMethod == "sametime" ? $"same weekday and time, previous {ext.SameTimeWeeks} weeks; spread over {Py.FormatG(ext.SameTimeSpreadDays)} days"
                                             : $"{ext.BaselineMethod}, window {ext.Window}");
        var (rel, _) = SpreadCrosscheck(mine.Value, ext);
        if (ext.BaselineMethod is "bollinger" or "ewma")
            checks.Add(new Check("Extreme", "Rolling statistics, second algorithm (two-pass)", $"largest difference {rel.ToString("0.0e+00", Inv)} of the data level",
                                 rel <= 1e-6, rel <= 1e-6 ? "" : "values differ"));
        Num("Extreme", "Upper and lower limits", [(t.UpperLimit, mine.Up, false), (t.LowerLimit, mine.Lo, false)], $"K_E {Fl(ext.KE)}");
        double zmax = mine.Z.Any(double.IsFinite) ? mine.Z.Where(v => !double.IsNaN(v)).Select(Math.Abs).Max() : double.NaN;
        Num("Extreme", "Z-score", [(t.ZScore, mine.Z, true)], $"max |Z| {Fx(zmax, 3)}");
        Cat("Extreme", "Extreme flags", Differs(t.ExtremeFlag, mine.Flag), $"{N0(mine.Flag.Count(f => f))} flagged");
        Cat("Extreme", "Extreme direction", Differs(t.ExtremeDirection, mine.Dir), $"{N0(mine.Dir.Count(d => d == "upper"))} upper, {N0(mine.Dir.Count(d => d == "lower"))} lower");
        Cat("Persistence", "States", Differs(t.State, mine.State),
            $"{N0(mine.State.Count(s => s == "Extreme triggered"))} events, {N0(mine.State.Count(s => s == "Persistent"))} Persistent, {N0(mine.State.Count(s => s == "Confirmed/Materialized Shift"))} Confirmed");
        Num("Persistence", "Persistence count and mean |Z|", [(t.PersistenceCount.Select(c => (double)c).ToArray(), mine.Count.Select(c => (double)c).ToArray(), false), (t.MeanZEvent, mine.Mz, true)],
            $"K_P {Fl(ext.KP)}, N_P {ext.NP}, N_M {ext.NM}, K_M {Fl(ext.KM)}");
        Num("Change", "Rate of change and its baseline", [(t.Roc, mine.Roc, false), (t.RocMeanBaseline, mine.Rm, false), (t.RocStdDev, mine.Rs, false), (t.RocZScore, mine.Rz, true)], "ROC, mean, spread, Z");
        Cat("Change", "Abnormal and material changes", Differs(t.AbnormalChangeFlag, mine.Ab) + Differs(t.MaterialChangeFlag, mine.MatChange),
            $"{N0(mine.Ab.Count(f => f))} abnormal, {N0(mine.MatChange.Count(f => f))} material");
        Num("Change", "Frequency count", [(t.FrequencyCount, mine.Freq, false)], "trailing window");
        Cat("Materiality", "Material extreme and Confirmed flags", Differs(t.MaterialExtremeFlag, mine.MatExtreme) + Differs(t.ConfirmedShiftFlag, mine.Confirmed),
            $"{N0(mine.MatExtreme.Count(f => f))} material extremes");
        double hi = mine.Score.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max();
        Num("Materiality", "Materiality score", [(t.MaterialityScore, mine.Score, true)], $"highest {(n > 0 ? Fx(hi, 2) : "0.00")}");
        var pairs = new (string Key, int Engine, int Mine)[]
        {
            ("extreme_periods", summary.ExtremePeriods, mine.Flag.Count(f => f)),
            ("persistent_periods", summary.PersistentPeriods, mine.State.Count(s => s == "Persistent")),
            ("confirmed_shift_periods", summary.ConfirmedShiftPeriods, mine.Confirmed.Count(f => f)),
            ("material_extreme_periods", summary.MaterialExtremePeriods, mine.MatExtreme.Count(f => f)),
            ("abnormal_change_periods", summary.AbnormalChangePeriods, mine.Ab.Count(f => f)),
            ("material_change_periods", summary.MaterialChangePeriods, mine.MatChange.Count(f => f)),
        };
        var badKeys = pairs.Where(p => p.Engine != p.Mine).Select(p => p.Key).ToList();
        checks.Add(new Check("Reports", "Report totals", string.Join(" / ", pairs.Select(p => p.Mine)), badKeys.Count == 0, badKeys.Count == 0 ? "" : "differs: " + string.Join(", ", badKeys)));
        return checks;
    }

    // ================================================================ data quality
    static List<(int A, int B)> Runs(bool[] mask, int minLen)
    {
        var outp = new List<(int, int)>();
        int i = 0, n = mask.Length;
        while (i < n)
        {
            if (mask[i])
            {
                int j = i;
                while (j + 1 < n && mask[j + 1]) j++;
                if (j - i + 1 >= minLen) outp.Add((i, j));
                i = j + 1;
            }
            else i++;
        }
        return outp;
    }

    public static string FmtT(DateTime? t) => t is not { } v ? "NaT" : v.Hour == 0 && v.Minute == 0 ? v.ToString("yyyy-MM-dd", Inv) : v.ToString("yyyy-MM-dd HH:mm", Inv);
    static string FmtN(double v) => !double.IsFinite(v) ? "-" : Math.Abs(v) >= 1000 ? Stats.Fixed(v, 0) : Stats.Fixed(v, 2);

    public sealed class Info
    {
        public double TypicalMinutes = double.NaN; public string Resolution = ""; public List<(int A, int B)> ZeroRuns = [];
        public bool Daily; public bool ZeroDevMissed; public double PerDay = 1;
    }

    public static (List<Check>, List<Finding>, Info) DataQuality(DateTime?[] ts, double[] x, AnalysisTable table, double[]? gapMinutes, ExtremeParams ext, string units,
                                                                 DateTime?[] tsAll, double[] gapAll)
    {
        var step = gapMinutes ?? Enumerable.Range(0, ts.Length).Select(i => i > 0 && ts[i] is { } a && ts[i - 1] is { } b ? (a - b).TotalMinutes : double.NaN).ToArray();
        double typical = step.Any(double.IsFinite) ? Py.Median(step.Where(double.IsFinite)) : double.NaN;
        double perDay = double.IsFinite(typical) && typical > 0 ? 1440 / typical : 1;
        string res = double.IsFinite(typical) ? (typical >= 1440 * 0.9 ? "daily or longer" : typical >= 55 ? "hourly" : $"every {Py.FormatG(typical)} minutes") : "unknown";
        string u = units.Length > 0 ? $" {units}" : "";
        var checks = new List<Check>();
        var findings = new List<Finding>();
        var info = new Info { TypicalMinutes = typical, Resolution = res };

        int nonfinite = x.Count(v => !double.IsFinite(v));
        checks.Add(new Check("Data", "Blank or non-numeric values", N0(nonfinite), nonfinite == 0, nonfinite == 0 ? "" : "Issue"));
        var seen = new HashSet<DateTime?>();
        int dup = ts.Count(t => !seen.Add(t));
        checks.Add(new Check("Data", "Duplicate timestamps", N0(dup), dup == 0, dup == 0 ? "" : "Issue"));
        if (dup > 0) findings.Add(new Finding("Medium", $"{N0(dup)} duplicate timestamps", ["Two or more readings share the same time. Check the export; duplicates distort the rolling baseline."]));

        int zmin = perDay <= 1.5 ? 3 : Math.Max(3, (int)Py.RoundInt(perDay / 4));
        var zeroRuns = Runs(x.Select(v => double.IsFinite(v) && v == 0).ToArray(), zmin);
        int zeroN = zeroRuns.Sum(r => r.B - r.A + 1);
        checks.Add(new Check("Data", $"Runs of zero readings ({zmin}+ in a row)", $"{zeroRuns.Count} run(s), {N0(zeroN)} readings", zeroRuns.Count == 0, zeroRuns.Count == 0 ? "" : "Issue"));
        info.ZeroRuns = zeroRuns;
        if (zeroRuns.Count > 0)
        {
            var lines = zeroRuns.OrderBy(r => r.A - r.B).Take(5).Select(r => $"{FmtT(ts[r.A])} to {FmtT(ts[r.B])}: {N0(r.B - r.A + 1)} readings of exactly 0{u}.").ToList();
            lines.Add("This is usually a meter or data-feed outage, not real values. The analysis treats the zeros as real: they pull the baseline down, can create Persistent / Confirmed events, and the return to normal afterwards can be flagged as an upper extreme.");
            findings.Add(new Finding("High", "Data outage: runs of zero readings", lines));
        }

        int fmin = Math.Max(6, (int)Py.RoundInt(perDay / 4));
        var same = new bool[x.Length];
        for (int i = 1; i < x.Length; i++) same[i] = double.IsFinite(x[i]) && x[i] == x[i - 1] && x[i] != 0;
        var flat = Runs(same, fmin - 1).Select(r => (A: r.A - 1, B: r.B)).ToList();
        checks.Add(new Check("Data", $"Flat (unchanged) readings ({fmin}+ in a row)", $"{flat.Count} run(s)", flat.Count == 0, flat.Count == 0 ? "" : "Issue"));
        if (flat.Count > 0)
        {
            var lines = flat.Take(5).Select(r => $"{FmtT(ts[r.A])} to {FmtT(ts[r.B])}: {N0(r.B - r.A + 1)} readings stuck at {FmtN(x[r.A])}{u}.").ToList();
            lines.Add("A value that does not move for this long usually means a stuck sensor or a value repeated by the export.");
            findings.Add(new Finding("Medium", "Flat (stuck) readings", lines));
        }

        // time gaps: on every reading in the file (Max time gap may have removed the reading after a gap)
        var big = double.IsFinite(typical) ? Enumerable.Range(0, gapAll.Length).Where(i => (double.IsNaN(gapAll[i]) ? 0 : gapAll[i]) > 3 * typical).ToList() : [];
        checks.Add(new Check("Data", "Time gaps (more than 3 reading intervals)", N0(big.Count), big.Count == 0, big.Count == 0 ? "" : "Issue"));
        if (big.Count > 0)
        {
            var top = big.OrderBy(i => -gapAll[i]).Take(5);
            var lines = top.Select(i => $"{FmtT(i > 0 ? tsAll[i - 1] : tsAll[^1])} to {FmtT(tsAll[i])}: {Stats.Fixed(gapAll[i] / 60, 1)} h without readings.").ToList();
            findings.Add(new Finding(big.Count > 3 ? "Medium" : "Low", $"{N0(big.Count)} time gap(s) in the data", lines));
        }
        int dst = step.Count(s => double.IsFinite(s) && Math.Abs(s - typical) == 60 && typical >= 1440 * 0.9);
        if (dst > 0) checks.Add(new Check("Data", "Daylight-saving days", $"{dst} reading(s) 23 h or 25 h apart", true, "Expected"));

        int neg = x.Count(v => double.IsFinite(v) && v < 0);
        bool posSeries = x.Any(double.IsFinite) && x.Where(double.IsFinite).Min() >= 0;
        checks.Add(new Check("Data", "Negative values", N0(neg), true, neg == 0 ? "" : "Note"));
        if (posSeries)
        {
            var ll = table.LowerLimit;
            int nl = ll.Count(v => v < 0);
            double llMin = ll.Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Min();
            checks.Add(new Check("Results", "Lower limit below zero (series never negative)", $"{N0(nl)} readings, lowest {FmtN(llMin)}{u}", nl == 0, nl == 0 ? "" : "Note"));
            if (nl > 0)
                findings.Add(new Finding("Medium", "Lower limit below zero",
                    [$"On {N0(nl)} readings the lower limit is below zero (lowest {FmtN(llMin)}{u}). That is correct for the method but impossible for this series, and it weakens detection of low readings."]));
        }

        if (zeroRuns.Count > 0 && table.Count == x.Length)
        {
            int confIn = zeroRuns.Sum(r => Enumerable.Range(r.A, r.B - r.A + 1).Count(i => table.State[i] == "Confirmed/Materialized Shift"));
            var after = new List<string>();
            foreach (var (a, b) in zeroRuns)
                for (int i = b + 1; i < Math.Min(x.Length, b + 1 + ext.Window); i++)
                    if (table.ExtremeDirection[i] == "upper") { after.Add(FmtT(ts[i])); break; }
            var lines = new List<string>();
            if (confIn > 0) lines.Add($"{N0(confIn)} Confirmed/Materialized Shift reading(s) fall inside the zero run(s).");
            if (after.Count > 0) lines.Add("Upper extremes right after a zero run (likely artefacts of the depressed baseline): " + string.Join(", ", after) + ".");
            if (lines.Count > 0) findings.Add(new Finding("High", "Results affected by the outage", lines));
        }

        bool daily = double.IsFinite(typical) && typical >= 1440 * 0.9;
        checks.Add(new Check("Method", "Reading interval", double.IsFinite(typical) ? $"{res} (typical {Py.FormatG(typical)} min)" : res, true, "Note"));
        double winH = double.IsFinite(typical) ? ext.Window * typical / 60 : double.NaN;
        string winTxt = winH >= 48 ? $"{ext.Window} readings = {Stats.Fixed(winH / 24, 1)} days" : $"{ext.Window} readings = {(double.IsNaN(winH) ? "nan" : Stats.Fixed(winH, 1))} hours";
        checks.Add(new Check("Method", "Baseline window covers", winTxt, true, "Note"));
        if (daily)
            findings.Add(new Finding("High", "AI report: hour-of-day method does not suit daily data",
            [
                "With one reading per day the AI report's typical daily cycle, Day/Night split, schedule-transition hours and hour-of-day charts have no meaning.",
                "It compares every day with a single all-period typical value, so seasonal peaks appear as abnormalities. Use this report, the statistical report and the monthly figures instead.",
            ]));
        bool missedAny = false;
        if (zeroRuns.Count > 0)
        {
            // same rule as the AI report: deviation from the typical value for the hour of day, flagged above 3 x MAD (x1.4826)
            var idx = Enumerable.Range(0, x.Length).Where(i => !double.IsNaN(x[i]) && ts[i] is not null).ToList();
            var byHour = idx.GroupBy(i => ts[i]!.Value.Hour).ToDictionary(g => g.Key, g => Py.Median(g.Select(i => x[i])));
            var dev = new Dictionary<int, double>();
            foreach (var i in idx) dev[i] = x[i] - byHour[ts[i]!.Value.Hour];
            double md = Py.Median(dev.Values);
            double thr = 3 * Py.Median(dev.Values.Select(v => Math.Abs(v - md))) * 1.4826;
            var missed = zeroRuns.Where(r => Enumerable.Range(r.A, r.B - r.A + 1).All(i => Math.Abs(dev.GetValueOrDefault(i, 0)) <= thr)).ToList();
            missedAny = missed.Count > 0;
            if (missedAny)
                findings.Add(new Finding("High", "AI report does not list the outage",
                    [$"The zero readings are closer to the typical value than the AI report's threshold (about {FmtN(thr)}{u}), so the outage does not appear among its abnormalities."]));
        }
        info.Daily = daily; info.ZeroDevMissed = missedAny; info.PerDay = perDay;
        return (checks, findings, info);
    }

    // ================================================================== document
    static (string Text, string Fill) ResultCell(Check c) =>
        c.Note is "Expected" or "Note" ? (c.Note, GREY) : c.Note == "Issue" ? ("Issue", RED) : c.Ok ? ("Match", GREEN) : ("Differs", RED);

    static (List<Check> Calc, List<Check> Dq, List<Finding> F, Info I, List<DateTime?> TsK) Checks(TimeAxis timestamps, double[] values, AnalysisResult result,
                                                                                                    ExtremeParams ext, ChangeParams chg, MaterialityWeights w, string units)
    {
        var table = result.Table;
        var gap = result.GapMinutes;
        var times = timestamps.Times;
        var mine = Recalculate(values, gap, ext, chg, w, times);
        var calc = CalculationChecks(table, mine, result.Summary, ext);
        var keep = result.Keep;
        var all = times ?? Enumerable.Range(0, values.Length).Select(_ => (DateTime?)null).ToArray();
        var tsK = all.Where((_, i) => keep[i]).ToList();
        var (dq, findings, info) = DataQuality(tsK.ToArray(), values.Where((_, i) => keep[i]).ToArray(), table, gap.Where((_, i) => keep[i]).ToArray(), ext, units, all, gap);
        var (_, sdNp) = SpreadCrosscheck(mine.Value, ext);
        var (nFlat, nNoisy, nFlag) = FlatWindows(mine.Value, table, sdNp);
        if (nFlat > 0)
        {
            dq.Add(new Check("Results", "Readings with a flat baseline window (Z undefined)", $"{N0(nFlat)} readings; {N0(nNoisy)} with a Z from rounding noise, {N0(nFlag)} flagged Extreme",
                             nNoisy == 0, nNoisy == 0 ? "Note" : "Issue"));
            if (nNoisy > 0)
                findings.Add(new Finding("Medium", "Z-score undefined where the readings are flat",
                [
                    $"On {N0(nFlat)} readings every value in the baseline window is the same (spread 0), so the Z-score is undefined. " +
                    $"On {N0(nNoisy)} of them the analysis still shows a Z-score, because it divides by a spread that is zero apart from floating-point rounding" +
                    (nFlag > 0 ? $", and {N0(nFlag)} are flagged Extreme because of it." : "."),
                    "These readings are usually a stuck sensor or repeated values (see the flat-readings finding). Treat their Z-scores, and any Extreme flags on them, as not meaningful.",
                ]));
        }
        return (calc, dq, findings, info, tsK);
    }

    public static (DocxBuilder Doc, Summary Summary) Build(TimeAxis timestamps, double[] values, AnalysisResult result, ExtremeParams ext, ChangeParams chg, MaterialityWeights w,
                                                           string location = "", string units = "", string sourceName = "", string valueColumn = "Value",
                                                           ChartSpec? chart = null, DateTime? generated = null)
    {
        var table = result.Table;
        var parts = ExtremeChangeEngine.SplitByGroup(timestamps, values, result);
        List<Check> calc = [], dq = [];
        List<Finding> findings = [];
        Info info;
        List<DateTime?> tsK = [];
        if (parts.Count > 0)
        {
            var infos = new List<Info>();
            foreach (var (label, tsB, vB, rB) in parts)
            {
                var (c, d, f, i, k) = Checks(tsB, vB, rB, ext, chg, w, units);
                calc.AddRange(c.Select(x => x with { Name = $"{label}: {x.Name}" }));
                dq.AddRange(d.Select(x => x with { Name = $"{label}: {x.Name}" }));
                findings.AddRange(f.Select(x => x with { Title = $"{label}: {x.Title}" }));
                infos.Add(i);
                tsK.AddRange(k);
            }
            info = infos[0];
            info.Daily = infos.Any(i => i.Daily);
            info.Resolution = string.Join("; ", infos.Select(i => i.Resolution).Where(r => r.Length > 0).Distinct());
            info.ZeroRuns = infos.SelectMany(i => i.ZeroRuns).ToList();
        }
        else (calc, dq, findings, info, tsK) = Checks(timestamps, values, result, ext, chg, w, units);
        bool calcOk = calc.All(c => c.Ok);
        bool dataOk = !findings.Any(f => f.Priority == "High");
        var order = new Dictionary<string, int> { ["High"] = 0, ["Medium"] = 1, ["Low"] = 2 };
        findings = findings.OrderBy(f => order[f.Priority]).ToList();     // stable, as list.sort

        var good = tsK.Where(t => t is not null).Select(t => t!.Value).ToList();
        string start = good.Count > 0 ? FmtT(good.Min()) : "", end = good.Count > 0 ? FmtT(good.Max()) : "";
        string loc = location.Length > 0 ? location : valueColumn;
        string u = units.Length > 0 ? $" ({units})" : "";

        var B = new DocxBuilder();
        B.TitleBlock("Due Diligence Report", "", $"{loc}{u}  |  {start} to {end}", infoSize: 11);
        B.Footer($"Due diligence  |  {loc}, {start} to {end}");

        B.H1("Conclusion");
        if (calcOk) B.P("Every value the analysis produced was recalculated independently from the readings and matches.", boldLead: "The calculations are correct. ");
        else B.P("Differences were found in: " + string.Join(", ", calc.Where(c => !c.Ok).Select(c => c.Name)) + ". See section 2.", boldLead: "Some calculations differ. ");
        if (dataOk && calcOk) B.P("No high-priority data or method issues were found.", boldLead: "The results can be used as they are. ");
        else if (dataOk) B.P("No high-priority data or method issues were found; the calculation differences above must be explained first.", boldLead: "Data and method: ");
        else B.P(string.Join("; ", findings.Where(f => f.Priority == "High").Select(f => f.Title)) + ".", boldLead: "But the results need care: ");
        B.Table(["Area", "Verdict"],
        [
            ["Calculations", calcOk ? "Correct - 0 differences" : "Differences found"],
            ["Data quality", !findings.Any(f => f.Priority is "High" or "Medium" && !f.Title.Contains("AI report")) ? "No issues" : "Issues found - see section 3"],
            ["Method fit", info.Daily ? "Hour-of-day parts of the AI report do not apply (daily data)" : "Suitable"],
        ], [2.0, 4.5], firstColBold: true);

        B.H1("1. What was reviewed");
        var s = result.Summary;
        B.Kv(
        [
            ["Source", sourceName.Length > 0 ? sourceName : "Current analysis"],
            ["Series", valueColumn],
            ["Period", $"{start} to {end}"],
            ["Readings", $"{N0(table.Count)} used of {N0(s.ReadingsInFile != 0 ? s.ReadingsInFile : values.Length)} in the file; {info.Resolution}"],
            ["Settings", $"{ext.BaselineMethod}, Window {ext.Window}, K_E {Py.FloatRepr(ext.KE)}, K_P {Py.FloatRepr(ext.KP)}, N_P {ext.NP}, N_M {ext.NM}, " +
                         $"K_M {Py.FloatRepr(ext.KM)}, N_exit {ext.NExit}; ROC window {chg.RocWindow}, baseline {chg.RocBaselineWindow}, " +
                         $"ROC_K {Py.FloatRepr(chg.RocK)}, frequency {chg.FrequencyWindow}/{chg.FrequencyMinCount}; Max time gap {Py.FormatG(ext.MaxGapMinutes)} min"],
            ["Method", "Each statistic was recalculated with separate code written from the framework rules (not by calling the analysis engine) and compared value by value with the engine's results."],
        ]);

        B.H1("2. Calculation checks");
        B.Table(["Area", "Check", "Detail", "Result"], calc.Select(c => (IReadOnlyList<string?>)[c.Area, c.Name, c.Detail + (c.Note.Length > 0 && !c.Ok ? $" - {c.Note}" : ""), ResultCell(c).Text]),
                [1.1, 2.3, 2.3, 0.8], fill: (r, col) => col == 3 ? ResultCell(calc[r]).Fill : null);
        B.H1("3. Data quality and method checks");
        B.Table(["Area", "Check", "Detail", "Result"], dq.Select(c => (IReadOnlyList<string?>)[c.Area, c.Name, c.Detail, ResultCell(c).Text]),
                [1.1, 2.3, 2.3, 0.8], fill: (r, col) => col == 3 ? ResultCell(dq[r]).Fill : null);

        B.H1("4. Findings");
        if (findings.Count == 0) B.P("No findings.");
        for (int i = 0; i < findings.Count; i++)
        {
            B.H2($"4.{i + 1} {findings[i].Title} ({findings[i].Priority})");
            foreach (var ln in findings[i].Lines) B.Bullet(ln);
        }
        if (chart is not null) B.Chart(chart, "Analysis chart: readings, normal range and flagged readings.");

        B.H1("5. Recommendations");
        var recs = new List<string[]>();
        if (info.ZeroRuns.Count > 0) recs.Add(["High", "Treat the zero runs as missing data: check the meter / export, exclude them, and run the analysis again (for example on the periods before and after)."]);
        if (info.Daily) recs.Add(["High", "For daily data use the statistical report and the monthly figures; read the AI report's hour-of-day and Day/Night parts as not applicable."]);
        if (findings.Any(f => f.Title.Contains("Lower limit"))) recs.Add(["Medium", "Read lower limits below zero as zero; consider the MAD or percentile method for consumption data."]);
        if (findings.Any(f => f.Title.Contains("gap"))) recs.Add(["Medium", "Check the time gaps; set Max time gap if readings after a gap should not join the baseline."]);
        if (findings.Any(f => f.Title.Contains("Z-score undefined"))) recs.Add(["Medium", "Ignore Z-scores and Extreme flags on flat readings; the analysis engine should treat a near-zero spread as zero (Z undefined)."]);
        if (findings.Any(f => f.Title.Contains("Flat"))) recs.Add(["Medium", "Check the sensor for the flat periods."]);
        if (!calcOk) recs.Insert(0, ["High", "Do not use these results until the calculation differences are explained."]);
        recs.Add(["Low", "Run the same data with a second Window setting before relying on a single Confirmed/Materialized Shift count."]);
        B.Table(["Priority", "Action"], recs.Select(r => (IReadOnlyList<string?>)r), [0.9, 5.6], fill: (r, c) => c == 0 ? PriorityFill[recs[r][0]] : null);

        B.H1("6. Final conclusion");
        string conclusion = calcOk && dataOk
            ? "The analysis is calculated correctly and no high-priority data or method issues were found. The results can be used as reported."
            : calcOk
                ? "The analysis is calculated correctly: every number traces back to the readings through the documented rules. The results should be read with the high-priority findings above in mind before they are used for decisions or customer reports."
                : "Calculation differences were found. Investigate them before using these results.";
        B.P(conclusion);
        B.P($"Generated {(generated ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", Inv)} by the Extreme & Change Analytics Lab (due diligence: independent recalculation and data checks).",
            size: 9, color: DocxBuilder.Muted, italic: true);
        var summary = new Summary
        {
            CalculationsOk = calcOk, DataOk = dataOk, Checks = calc.Count + dq.Count, Differences = calc.Count(c => !c.Ok), Findings = findings.Count,
            HighFindings = findings.Count(f => f.Priority == "High"), FindingsList = findings.Select(f => (f.Priority, f.Title)).ToList(), Conclusion = conclusion,
        };
        return (B, summary);
    }
}
