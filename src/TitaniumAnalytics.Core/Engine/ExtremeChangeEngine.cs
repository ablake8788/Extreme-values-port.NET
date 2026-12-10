using System.Security.Cryptography;
using System.Text;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Engine;

/// <summary>
/// The Consolidated Standardized Time-Series Analytics Framework (port of extreme_change_engine.py):
///   Channel 1 (Extreme):    is the value outside its normal range?
///   Channel 2 (Change):     is the series' rate of movement abnormal?
///   Persistence/Hysteresis: how long has a deviation sustained?
///   Materiality:            is the deviation significant enough to report?
/// Six baseline methods for the Extreme channel: bollinger, ewma, percentile, iqr, mad, sametime.
/// The Change channel always uses its own standardized rate-of-change baseline.
/// </summary>
public static class ExtremeChangeEngine
{
    public const int SameTimeMinRefs = 2;
    public const double MadToSd = 1.4826;

    public const string StateNormal = "Normal";
    public const string StateTriggered = "Extreme triggered";
    public const string StateElevated = "Extreme/elevated";
    public const string StatePersistent = "Persistent";
    public const string StateConfirmed = "Confirmed/Materialized Shift";
    public const string StateEnds = "Persistence ends";

    // ------------------------------------------------------------------ same-time baseline
    /// <summary>
    /// Same-time (schedule-aware) baseline. centre = median of the readings at the same weekday and time
    /// of day in each of the previous <paramref name="weeks"/> weeks (nearest reading to t - k weeks within
    /// half the normal interval; needs 2). spread = 1.4826 x the median |reading - centre| over the last
    /// <paramref name="spreadDays"/> days. Returns (centre, spread, step minutes) in the input order.
    /// </summary>
    public static (double[] Centre, double[] Spread, double Step) SameTimeParts(
        DateTime?[] timestamps, double[] values, int weeks = 4, double spreadDays = 7.0)
    {
        int n = values.Length;
        if (timestamps.All(t => t is null)) throw new ArgumentException("The same-time baseline needs a time column.");
        const long NaT = long.MinValue;
        long[] raw = timestamps.Select(t => t?.Ticks ?? NaT).ToArray();
        // stable argsort; numpy sorts NaT to the end
        int[] order = Enumerable.Range(0, n).OrderBy(i => raw[i] == NaT ? long.MaxValue : raw[i]).ToArray();
        long[] ts = order.Select(i => raw[i]).ToArray();
        double[] vs = order.Select(i => values[i]).ToArray();

        // normal reading interval: median of the positive gaps, whole seconds (timedelta64[s]) / 60
        var diffs = new List<double>();
        for (int i = 1; i < n; i++)
        {
            if (ts[i] == NaT || ts[i - 1] == NaT) continue;
            long sec = (ts[i] - ts[i - 1]) / TimeSpan.TicksPerSecond;   // truncation, like astype("timedelta64[s]")
            double d = sec / 60.0;
            if (d > 0) diffs.Add(d);
        }
        double step = diffs.Count > 0 ? Py.Median(diffs) : 1440.0;
        long tol = (long)Math.Round(Math.Max(step / 2.0, 0.5) * TimeSpan.TicksPerMinute);

        // reference readings (valid time and value), sorted by time
        var refT = new List<long>(); var refV = new List<double>();
        for (int i = 0; i < n; i++)
            if (ts[i] != NaT && double.IsFinite(vs[i])) { refT.Add(ts[i]); refV.Add(vs[i]); }
        long[] rt = refT.ToArray(); double[] rv = refV.ToArray();

        int w = Math.Max(weeks, 1);
        var refs = new double[n, w];
        for (int i = 0; i < n; i++) for (int k = 0; k < w; k++) refs[i, k] = double.NaN;
        for (int k = 1; k <= w; k++)
        {
            long shift = TimeSpan.FromDays(7 * k).Ticks;
            for (int i = 0; i < n; i++)
            {
                if (ts[i] == NaT) continue;
                long q = ts[i] - shift;
                refs[i, k - 1] = AsofNearest(rt, rv, q, tol);
            }
        }
        var centreS = new double[n];
        var buf = new double[w];
        for (int i = 0; i < n; i++)
        {
            int c = 0;
            for (int k = 0; k < w; k++) if (double.IsFinite(refs[i, k])) buf[c++] = refs[i, k];
            centreS[i] = c >= SameTimeMinRefs ? Py.MedianInPlace(buf, c) : double.NaN;
        }
        var resid = new double[n];
        for (int i = 0; i < n; i++) resid[i] = Math.Abs(vs[i] - centreS[i]);
        double perDay = step > 0 ? 1440.0 / step : 1.0;
        int minp = (int)Math.Max(3, Py.RoundInt(perDay));
        var spreadS = Enumerable.Repeat(double.NaN, n).ToArray();
        var good = Enumerable.Range(0, n).Where(i => ts[i] != NaT).ToArray();
        var med = Rolling.TimeWindowMedian(good.Select(i => ts[i]).ToArray(), good.Select(i => resid[i]).ToArray(),
                                           (long)Math.Round(spreadDays * TimeSpan.TicksPerDay), minp);
        for (int j = 0; j < good.Length; j++) spreadS[good[j]] = med[j];
        for (int i = 0; i < n; i++) spreadS[i] = MadToSd * spreadS[i];
        var centre = new double[n]; var spread = new double[n];
        for (int i = 0; i < n; i++) { centre[order[i]] = centreS[i]; spread[order[i]] = spreadS[i]; }
        return (centre, spread, step);
    }

    /// <summary>pd.merge_asof(direction="nearest", tolerance) for one query time (ties: the earlier reading).</summary>
    static double AsofNearest(long[] t, double[] v, long q, long tol)
    {
        if (t.Length == 0) return double.NaN;
        // backward: last index with t <= q ; forward: first index with t >= q
        int lo = 0, hi = t.Length;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (t[mid] <= q) lo = mid + 1; else hi = mid; }
        int back = lo - 1;
        lo = 0; hi = t.Length;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (t[mid] < q) lo = mid + 1; else hi = mid; }
        int fwd = lo < t.Length ? lo : -1;
        long bd = back >= 0 ? q - t[back] : long.MaxValue;
        long fd = fwd >= 0 ? t[fwd] - q : long.MaxValue;
        int pick; long dist;
        if (fd < bd) { pick = fwd; dist = fd; } else { pick = back; dist = bd; }
        if (pick < 0 || dist > tol) return double.NaN;
        return v[pick];
    }

    // ------------------------------------------------------------------ extreme channel
    public sealed record Baseline(double[] Ma, double[] Sigma, double[] Upper, double[] Lower, double[] Z);

    public static Baseline ComputeBaseline(double[] x, TimeAxis index, ExtremeParams p)
    {
        int n = x.Length;
        double[] Fill(double v) => Enumerable.Repeat(v, n).ToArray();
        switch (p.BaselineMethod)
        {
            case "bollinger":
            case "ewma":
            {
                var ma = p.BaselineMethod == "bollinger" ? Rolling.Mean(x, p.Window, 2) : Rolling.EwmMean(x, p.EwmaAlpha);
                var sigma = Rolling.Std(x, p.Window, 2);
                var up = new double[n]; var lo = new double[n]; var z = new double[n];
                for (int i = 0; i < n; i++)
                {
                    up[i] = ma[i] + p.KE * sigma[i];
                    lo[i] = ma[i] - p.KE * sigma[i];
                    z[i] = (x[i] - ma[i]) / sigma[i];
                }
                return new Baseline(ma, sigma, up, lo, z);
            }
            case "mad":
            {
                var med = Rolling.ExpandingMedian(x, 2);
                var mad = Rolling.Mad(x, p.Window, 2);
                var up = new double[n]; var lo = new double[n]; var z = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double safe = mad[i] == 0 ? double.NaN : mad[i];
                    z[i] = 0.6745 * (x[i] - med[i]) / safe;
                    up[i] = med[i] + (p.KE / 0.6745) * safe;
                    lo[i] = med[i] - (p.KE / 0.6745) * safe;
                }
                return new Baseline(med, mad, up, lo, z);
            }
            case "percentile":
            case "iqr":
            {
                double upQ, loQ;
                var sorted = x.Where(v => !double.IsNaN(v)).ToArray();
                Array.Sort(sorted);
                if (p.BaselineMethod == "percentile")
                {
                    loQ = Py.QuantileSorted(sorted, p.PercentileP);
                    upQ = Py.QuantileSorted(sorted, 1 - p.PercentileP);
                }
                else
                {
                    double q1 = Py.QuantileSorted(sorted, 0.25), q3 = Py.QuantileSorted(sorted, 0.75);
                    double iqr = q3 - q1;
                    upQ = q3 + p.KIqr * iqr;
                    loQ = q1 - p.KIqr * iqr;
                }
                double mean = Py.Mean(x), std = Py.Std(x);
                var z = new double[n];
                bool truthy = std != 0;    // Python: "if overall_std" (NaN is truthy)
                for (int i = 0; i < n; i++) z[i] = truthy ? (x[i] - mean) / std : x[i] * 0;
                return new Baseline(Fill(mean), Fill(std), Fill(upQ), Fill(loQ), z);
            }
            case "sametime":
            {
                var times = index.AsDateTimes() ?? throw new ArgumentException("The same-time baseline needs a time column.");
                var (centre, spread, _) = SameTimeParts(times, x, p.SameTimeWeeks, p.SameTimeSpreadDays);
                var up = new double[n]; var lo = new double[n]; var z = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double safe = spread[i] == 0 ? double.NaN : spread[i];
                    z[i] = (x[i] - centre[i]) / safe;
                    up[i] = centre[i] + p.KE * safe;
                    lo[i] = centre[i] - p.KE * safe;
                }
                return new Baseline(centre, spread, up, lo, z);
            }
            default:
                throw new ArgumentException($"Unknown baseline_method: {p.BaselineMethod}");
        }
    }

    // ------------------------------------------------------------------ time gaps
    /// <summary>
    /// Minutes since the previous reading, and True for each reading whose gap is longer than
    /// maxGapMinutes (removed). Off when maxGapMinutes &lt;= 0, without a time column, or when
    /// readings are normally that far apart.
    /// </summary>
    public static (double[] GapMin, bool[] Skip, string Note) TimeGaps(DateTime?[]? times, int n, double maxGapMinutes)
    {
        var gap = Enumerable.Repeat(double.NaN, n).ToArray();
        var skip = new bool[n];
        const string noTime = "Max time gap not applied: no time column.";
        if (n == 0 || times is null || times.All(t => t is null)) return (gap, skip, noTime);
        for (int i = 1; i < n; i++)
            if (times[i] is { } a && times[i - 1] is { } b)
                gap[i] = (a - b).Ticks / (double)TimeSpan.TicksPerSecond / 60.0;
        if (!(maxGapMinutes > 0)) return (gap, skip, "Max time gap is off.");
        var finite = gap.Where(double.IsFinite).ToList();
        double typical = finite.Count > 0 ? Py.Median(finite) : 0.0;
        if (typical >= maxGapMinutes)
            return (gap, skip, $"Max time gap not applied: readings are normally {Py.FormatG(typical)} min apart, " +
                               $"which is not shorter than {Py.FormatG(maxGapMinutes)} min.");
        for (int i = 0; i < n; i++) skip[i] = (double.IsNaN(gap[i]) ? 0.0 : gap[i]) > maxGapMinutes;
        return (gap, skip, "");
    }

    // ------------------------------------------------------------------ one series
    public static AnalysisResult RunCore(TimeAxis timestamps, double[] values, ExtremeParams ep, ChangeParams cp,
                                         MaterialityWeights w, DateTime?[]? gapTimes = null)
    {
        int nIn = values.Length;
        var gapIndex = gapTimes is not null && gapTimes.Length == nIn ? gapTimes : timestamps.AsDateTimes();
        if (timestamps.Numbers is not null && (gapTimes is null || gapTimes.Length != nIn)) gapIndex = null;
        var (gapMin, skip, note) = TimeGaps(gapIndex, nIn, ep.MaxGapMinutes);
        var keepIdx = Enumerable.Range(0, nIn).Where(i => !skip[i]).ToArray();
        var keep = skip.Select(s => !s).ToArray();
        double[] x = keepIdx.Select(i => values[i]).ToArray();
        var ts = timestamps.Take(keepIdx);
        int n = x.Length;

        // Extreme channel
        var b = ComputeBaseline(x, ts, ep);
        bool direct = ep.BaselineMethod is "percentile" or "iqr";
        var extreme = new bool[n];
        var dir = new string[n];
        var du = new double[n]; var dl = new double[n]; var dup = new double[n]; var dlp = new double[n];
        for (int i = 0; i < n; i++)
        {
            extreme[i] = direct ? (x[i] > b.Upper[i] || x[i] < b.Lower[i]) : Math.Abs(b.Z[i]) >= ep.KE;
            dir[i] = x[i] > b.Upper[i] ? "upper" : x[i] < b.Lower[i] ? "lower" : "none";
            du[i] = x[i] - b.Upper[i];
            dl[i] = b.Lower[i] - x[i];
            dup[i] = b.Upper[i] != 0 ? du[i] / b.Upper[i] * 100 : double.NaN;
            dlp[i] = b.Lower[i] != 0 ? dl[i] / b.Lower[i] * 100 : double.NaN;
        }

        // Persistence / hysteresis state machine
        var states = new string[n];
        var pc = new int[n];
        var evStart = Enumerable.Repeat(-1, n).ToArray();
        var evEnd = Enumerable.Repeat(-1, n).ToArray();
        var meanZ = Enumerable.Repeat(double.NaN, n).ToArray();
        bool inEvent = false; int persistence = 0, exitStreak = 0, startIdx = -1, eventLen = 0;
        double absSum = 0; int absN = 0;
        void Add(double v) { if (!double.IsNaN(v)) { absSum += Math.Abs(v); absN++; } }
        double MeanAbs() => absN > 0 ? absSum / absN : double.NaN;
        for (int i = 0; i < n; i++)
        {
            double zi = b.Z[i];
            bool continuation = !double.IsNaN(zi) && Math.Abs(zi) >= ep.KP;
            if (!inEvent)
            {
                if (extreme[i])
                {
                    inEvent = true; persistence = 1; eventLen = 1; absSum = 0; absN = 0; Add(zi);
                    startIdx = i; exitStreak = 0; states[i] = StateTriggered;
                }
                else { persistence = 0; states[i] = StateNormal; }
            }
            else if (continuation)
            {
                exitStreak = 0; persistence++; eventLen++; Add(zi);
                double m = MeanAbs();
                states[i] = persistence >= ep.NM && m >= ep.KM ? StateConfirmed
                    : persistence >= ep.NP ? StatePersistent : StateElevated;
            }
            else
            {
                exitStreak++;
                if (exitStreak >= ep.NExit)
                {
                    states[i] = StateEnds;
                    evEnd[startIdx] = i;
                    inEvent = false; persistence = 0; eventLen = 0; absSum = 0; absN = 0; startIdx = -1;
                }
                else
                {
                    persistence++; eventLen++; Add(zi);
                    states[i] = persistence >= ep.NP ? StatePersistent : StateElevated;
                }
            }
            pc[i] = persistence;
            if (startIdx >= 0)
            {
                evStart[i] = startIdx;
                meanZ[i] = eventLen > 0 ? MeanAbs() : double.NaN;
            }
        }

        // Change / rate-of-change channel
        var deltaX = new double[n]; var roc = new double[n];
        int h = cp.RocWindow;
        for (int i = 0; i < n; i++)
        {
            deltaX[i] = i >= 1 ? x[i] - x[i - 1] : double.NaN;
            roc[i] = (i - h >= 0 && i - h < n) ? (x[i] - x[i - h]) / h : double.NaN;
        }
        if (h == 0) for (int i = 0; i < n; i++) roc[i] = (x[i] - x[i]) / h;
        var rocMean = Rolling.Mean(roc, cp.RocBaselineWindow, 2);
        var rocSigma = Rolling.Std(roc, cp.RocBaselineWindow, 2);
        var zRoc = new double[n]; var abnormal = new bool[n]; var abnD = new double[n];
        for (int i = 0; i < n; i++)
        {
            zRoc[i] = (roc[i] - rocMean[i]) / rocSigma[i];
            abnormal[i] = Math.Abs(zRoc[i]) >= cp.RocK;
            abnD[i] = abnormal[i] ? 1 : 0;
        }
        var freq = Rolling.Sum(abnD, cp.FrequencyWindow, 1);
        var materialChange = new bool[n];
        for (int i = 0; i < n; i++) materialChange[i] = abnormal[i] && freq[i] >= cp.FrequencyMinCount;

        // Materiality
        var materialExtreme = new bool[n]; var confirmed = new bool[n]; var score = new double[n];
        for (int i = 0; i < n; i++)
        {
            materialExtreme[i] = extreme[i] && pc[i] >= ep.NP;
            confirmed[i] = states[i] == StateConfirmed;
            double mag = Math.Min(Math.Abs(b.Z[i]) / ep.KE, 3) / 3;
            double dur = Math.Min((double)pc[i] / ep.NM, 1);
            double fr = Math.Min(freq[i] / Math.Max(ep.NM, 1), 1);
            if (double.IsNaN(Math.Abs(b.Z[i]) / ep.KE)) mag = double.NaN;   // clip keeps NaN
            score[i] = Py.Round(w.WMagnitude * (double.IsNaN(mag) ? 0 : mag)
                                + w.WDuration * (double.IsNaN(dur) ? 0 : dur)
                                + w.WFrequency * (double.IsNaN(fr) ? 0 : fr), 4);
        }

        var gapKept = keepIdx.Select(i => Py.Round(gapMin[i], 2)).ToArray();
        var table = new AnalysisTable
        {
            Timestamp = ts, Value = x, MovingAverage = b.Ma, RollingStdDev = b.Sigma, UpperLimit = b.Upper,
            LowerLimit = b.Lower, ZScore = b.Z, ExtremeFlag = extreme, ExtremeDirection = dir, DeltaUpper = du,
            DeltaLower = dl, DeltaUpperPct = dup, DeltaLowerPct = dlp, State = states, PersistenceCount = pc,
            EventStartRow = evStart, EventEndRow = evEnd, MeanZEvent = meanZ, DeltaX = deltaX, Roc = roc,
            RocMeanBaseline = rocMean, RocStdDev = rocSigma, RocZScore = zRoc, AbnormalChangeFlag = abnormal,
            FrequencyCount = freq, MaterialChangeFlag = materialChange, MaterialExtremeFlag = materialExtreme,
            ConfirmedShiftFlag = confirmed, MaterialityScore = score, TimeGapMin = gapKept,
        };
        double maxZ = double.NaN;
        foreach (var z in b.Z) if (!double.IsNaN(z)) maxZ = double.IsNaN(maxZ) ? Math.Abs(z) : Math.Max(maxZ, Math.Abs(z));
        var summary = new AnalysisSummary
        {
            RowCount = n,
            ReadingsInFile = nIn,
            BaselineMethod = ep.BaselineMethod,
            ExtremePeriods = extreme.Count(f => f),
            PersistentPeriods = states.Count(s => s == StatePersistent),
            ConfirmedShiftPeriods = states.Count(s => s == StateConfirmed),
            MaterialExtremePeriods = materialExtreme.Count(f => f),
            AbnormalChangePeriods = abnormal.Count(f => f),
            MaterialChangePeriods = materialChange.Count(f => f),
            MaxGapMinutes = ep.MaxGapMinutes,
            SkippedReadings = skip.Count(s => s),
            MaxGapNote = note,
            MaxAbsZScore = n > 0 && double.IsFinite(maxZ) ? maxZ : null,   // JSON cannot carry NaN / inf
        };
        return new AnalysisResult { Table = table, Summary = summary, Keep = keep, GapMinutes = gapMin };
    }

    // ------------------------------------------------------------------ cache
    static readonly LinkedList<(string Key, AnalysisResult Result)> Cache = new();
    static readonly object CacheLock = new();
    public const int ResultCacheSize = 6;

    public static void ClearResultCache() { lock (CacheLock) Cache.Clear(); }

    static string Fingerprint(TimeAxis ts, double[] values, ExtremeParams ep, ChangeParams cp, MaterialityWeights w, DateTime?[]? gap)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        for (int i = 0; i < ts.Length; i++) h.AppendData(Encoding.UTF8.GetBytes((ts.Text(i) ?? "NaT") + "|"));
        var vb = new byte[values.Length * 8];
        Buffer.BlockCopy(values, 0, vb, 0, vb.Length);
        h.AppendData(vb);
        if (gap is null) h.AppendData("none|"u8);
        else foreach (var g in gap) h.AppendData(BitConverter.GetBytes(g?.Ticks ?? -1));
        h.AppendData(Encoding.UTF8.GetBytes($"{ep}{cp}{w}"));
        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// <summary>
    /// Runs the analysis of one series. gapTimes (optional): the true UTC time of each reading, so a
    /// daylight-saving change is never taken for a gap. Results are cached (same input -> same result).
    /// </summary>
    public static AnalysisResult RunAnalysis(TimeAxis timestamps, double[] values, ExtremeParams ep, ChangeParams cp,
                                             MaterialityWeights w, DateTime?[]? gapTimes = null)
    {
        string key = Fingerprint(timestamps, values, ep, cp, w, gapTimes);
        lock (CacheLock)
        {
            for (var node = Cache.First; node is not null; node = node.Next)
                if (node.Value.Key == key)
                {
                    Cache.Remove(node);
                    Cache.AddLast(node);
                    return Copy(node.Value.Result);
                }
        }
        var res = RunCore(timestamps, values, ep, cp, w, gapTimes);
        lock (CacheLock)
        {
            Cache.AddLast((key, Copy(res)));
            while (Cache.Count > ResultCacheSize) Cache.RemoveFirst();
        }
        return res;
    }

    static AnalysisResult Copy(AnalysisResult r) => new()
    {
        Table = r.Table.Slice(0, r.Table.Count),
        Summary = r.Summary.Clone(),
        Keep = (bool[])r.Keep.Clone(),
        GapMinutes = (double[])r.GapMinutes.Clone(),
    };

    // ------------------------------------------------------------------ several sites
    /// <summary>
    /// "All sites": readings come block by block (one per site / sensor). Each block is analysed on its
    /// own and the results are joined in the same order.
    /// </summary>
    public static AnalysisResult RunGroupedAnalysis(TimeAxis timestamps, double[] values, IReadOnlyList<string>? groups,
                                                    ExtremeParams ep, ChangeParams cp, MaterialityWeights w,
                                                    DateTime?[]? gapTimes = null)
    {
        int n = values.Length;
        if (groups is null || groups.Count != n || groups.Distinct().Count() < 2)
            return RunAnalysis(timestamps, values, ep, cp, w, gapTimes);
        var blocks = new List<(int A, int B)>();
        int start = 0;
        for (int i = 1; i <= n; i++)
            if (i == n || groups[i] != groups[start]) { blocks.Add((start, i)); start = i; }
        var gt = gapTimes is not null && gapTimes.Length == n ? gapTimes : null;
        var results = new List<AnalysisResult>();
        foreach (var (a, b) in blocks)
        {
            if (b - a < 5)
                throw new ArgumentException($"'{groups[a]}' has only {b - a} readings - at least 5 are needed for each site.");
            results.Add(RunAnalysis(timestamps.Slice(a, b - a), values[a..b], ep, cp, w, gt?[a..b]));
        }
        var sums = results.Select(r => r.Summary).ToList();
        var summary = sums[0].Clone();
        summary.RowCount = sums.Sum(s => s.RowCount);
        summary.ReadingsInFile = sums.Sum(s => s.ReadingsInFile);
        summary.ExtremePeriods = sums.Sum(s => s.ExtremePeriods);
        summary.PersistentPeriods = sums.Sum(s => s.PersistentPeriods);
        summary.ConfirmedShiftPeriods = sums.Sum(s => s.ConfirmedShiftPeriods);
        summary.MaterialExtremePeriods = sums.Sum(s => s.MaterialExtremePeriods);
        summary.AbnormalChangePeriods = sums.Sum(s => s.AbnormalChangePeriods);
        summary.MaterialChangePeriods = sums.Sum(s => s.MaterialChangePeriods);
        summary.SkippedReadings = sums.Sum(s => s.SkippedReadings);
        var zs = sums.Where(s => s.MaxAbsZScore is not null).Select(s => s.MaxAbsZScore!.Value).ToList();
        summary.MaxAbsZScore = zs.Count > 0 ? zs.Max() : null;
        var notes = blocks.Zip(sums).Where(x => !string.IsNullOrEmpty(x.Second.MaxGapNote))
                          .Select(x => $"{groups[x.First.A]}: {x.Second.MaxGapNote}").ToList();
        summary.MaxGapNote = notes.Count > 0 ? string.Join(" | ", notes) : sums[0].MaxGapNote;
        summary.Groups = blocks.Zip(sums).Select(x => new GroupSummary
        {
            Group = groups[x.First.A], Readings = x.First.B - x.First.A, RowCount = x.Second.RowCount,
            ExtremePeriods = x.Second.ExtremePeriods, Summary = x.Second.Clone(),
        }).ToList();
        return new AnalysisResult
        {
            Table = AnalysisTable.Concat(results.Select(r => r.Table).ToList()),
            Summary = summary,
            Keep = results.SelectMany(r => r.Keep).ToArray(),
            GapMinutes = results.SelectMany(r => r.GapMinutes).ToArray(),
        };
    }

    /// <summary>The parts of an "All sites" result, one per site / sensor; empty for one series.</summary>
    public static List<(string Label, TimeAxis Times, double[] Values, AnalysisResult Result)> SplitByGroup(
        TimeAxis timestamps, double[] values, AnalysisResult result)
    {
        var parts = new List<(string, TimeAxis, double[], AnalysisResult)>();
        var groups = result.Summary.Groups;
        if (groups is null || groups.Count < 2 || groups.Sum(g => g.Readings) != values.Length
            || groups.Sum(g => g.RowCount) != result.Table.Count) return parts;
        var series = result.Summary.Series ?? [];
        int a = 0, r0 = 0;
        for (int k = 0; k < groups.Count; k++)
        {
            var g = groups[k];
            int b = a + g.Readings, r1 = r0 + g.RowCount;
            string sid = k < series.Count ? series[k].SensorId : "";
            string label = g.Group + (sid.Length > 0 && !sid.EndsWith("IDs") ? $" · SensorID {sid}" : "");
            var sub = new AnalysisResult
            {
                Table = result.Table.Slice(r0, r1 - r0), Summary = g.Summary.Clone(),
                Keep = result.Keep[a..b], GapMinutes = result.GapMinutes[a..b],
            };
            parts.Add((label, timestamps.Slice(a, b - a), values[a..b], sub));
            a = b; r0 = r1;
        }
        return parts;
    }
}
