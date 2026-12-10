using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Util;
using static TitaniumAnalytics.Core.Trends.Stats;

namespace TitaniumAnalytics.Core.Trends;

/// <summary>
/// Port of forecasting.py: day-ahead and 7-day forecasts for readings taken during the day, tested on past days.
/// Three methods (same hour yesterday; same weekday + level; additive Holt-Winters with a daily pattern) blended
/// every day by 1 / error^2 over the previous 7 days. Range = 98% of the errors in the days before the test window.
/// </summary>
public static class Forecasting
{
    public const int LeadDays = 7;
    public const double RangeQ = 0.98;
    public const double HwAlpha = 0.2, HwGamma = 0.1;
    public const int WeightDays = 7;
    static readonly string[] Names = ["yesterday", "same weekday + level", "seasonal smoothing"];

    /// <summary>Hourly means on an hourly grid from midnight; gaps of up to 3 hours interpolated (pandas limit=3, inside only).</summary>
    public static (DateTime[] Hours, double[] Y) HourlySeries(TrendData d)
    {
        var first = TrendInsights.FloorHour(d.Ts[0]);
        var lastBin = TrendInsights.FloorHour(d.Ts[^1]);
        var start = first.Date;
        var end = lastBin.Date.AddHours(23);
        int n = (int)((end - start).TotalHours) + 1;
        var sum = new double[n]; var cnt = new int[n];
        for (int i = 0; i < d.Count; i++)
        {
            int k = (int)((TrendInsights.FloorHour(d.Ts[i]) - start).TotalHours);
            sum[k] += d.V[i]; cnt[k]++;
        }
        // resample().mean(): pandas sums each bin in order; same as a plain loop for these sizes
        var y = new double[n];
        for (int k = 0; k < n; k++) y[k] = cnt[k] > 0 ? BinMean(d, start, k) : double.NaN;
        // interpolate(limit=3, limit_area="inside"): linear on positions, at most 3 NaN from the start of each gap
        int last = -1;
        for (int k = 0; k < n; k++)
        {
            if (double.IsNaN(y[k])) continue;
            if (last >= 0 && k - last > 1)
                for (int j = last + 1; j < k && j <= last + 3; j++)
                    y[j] = y[last] + (y[k] - y[last]) * (j - last) / (double)(k - last);
            last = k;
        }
        var hours = Enumerable.Range(0, n).Select(k => start.AddHours(k)).ToArray();
        return (hours, y);
    }

    static double BinMean(TrendData d, DateTime start, int k)
    {
        // values of bin k (in time order) -> mean as pandas computes it (sum / count)
        var a = start.AddHours(k); var b = a.AddHours(1);
        int lo = Array.BinarySearch(d.Ts, a); if (lo < 0) lo = ~lo; else while (lo > 0 && d.Ts[lo - 1] == a) lo--;
        double s = 0; int c = 0;
        for (int i = lo; i < d.Count && d.Ts[i] < b; i++) { s += d.V[i]; c++; }
        return s / c;
    }

    static double[] Shift(double[] y, int k)
    {
        var o = Enumerable.Repeat(double.NaN, y.Length).ToArray();
        if (k < y.Length) Array.Copy(y, 0, o, k, y.Length - k);
        return o;
    }

    public static double[] Yesterday(double[] y, int lead) => Shift(y, 24 * lead);

    public static double[] Weekday(double[] y, int lead)
    {
        if (lead > 7) return Enumerable.Repeat(double.NaN, y.Length).ToArray();
        var st = Enumerable.Range(1, 4).Select(j => Shift(y, 168 * j)).ToArray();
        var o = new double[y.Length]; var buf = new double[4];
        for (int i = 0; i < y.Length; i++)
        {
            int c = 0;
            foreach (var s in st) if (double.IsFinite(s[i])) buf[c++] = s[i];
            o[i] = c >= 2 ? Py.MedianInPlace(buf, c) : double.NaN;
        }
        return o;
    }

    public static double[] WeekdayLevel(double[] y, int lead, double shrink)
    {
        var bas = Weekday(y, lead);
        if (shrink == 0) return bas;
        var base1 = Weekday(y, 1);
        int n = y.Length, nd = (n - 1) / 24 + 1;
        var g = new double[nd];
        for (int dd = 0; dd < nd; dd++)
            g[dd] = Py.Mean(Enumerable.Range(dd * 24, Math.Min(24, n - dd * 24)).Select(i => y[i] - base1[i]));
        var o = new double[n];
        for (int i = 0; i < n; i++)
        {
            int src = i / 24 - lead;
            double corr = src >= 0 ? g[src] : double.NaN;
            o[i] = bas[i] + shrink * (double.IsNaN(corr) ? 0.0 : corr);
        }
        return o;
    }

    /// <summary>Additive Holt-Winters without trend; forecasts from each origin (index = start of that hour).</summary>
    public static (double Fit, Dictionary<int, double[]> Out) HoltWinters(double[] y, int m, double alpha, double gamma, IEnumerable<int> origins, int horizon)
    {
        int n = y.Length;
        var first = Enumerable.Range(0, n).Where(i => double.IsFinite(y[i])).ToList();
        var outD = new Dictionary<int, double[]>();
        if (first.Count < 2 * m) return (double.PositiveInfinity, outD);
        int i0 = first[0];
        var init = y.Skip(i0).Take(2 * m).ToArray();
        if (init.Count(double.IsNaN) / (double)init.Length > 0.5) return (double.PositiveInfinity, outD);
        double lvl = Py.Mean(init);
        var seas = new double[m];
        for (int k = 0; k < m; k++)
        {
            var vals = new List<double>();
            for (int j = k; j < init.Length; j += m) if (double.IsFinite(init[j])) vals.Add(init[j]);
            seas[(i0 + k) % m] = vals.Count > 0 ? Py.Mean(vals) - lvl : 0.0;
        }
        var want = origins.ToHashSet();
        double errSum = 0; int errN = 0;
        for (int i = i0; i < n; i++)
        {
            if (want.Contains(i))
            {
                var f = new double[horizon];
                for (int h = 0; h < horizon; h++) f[h] = lvl + seas[(i + h) % m];
                outD[i] = f;
            }
            double pred = lvl + seas[i % m];
            double x = y[i];
            if (!double.IsFinite(x)) continue;
            if (i >= i0 + 2 * m) { errSum += Math.Abs(x - pred); errN++; }
            double oldS = seas[i % m];
            double newLvl = alpha * (x - oldS) + (1 - alpha) * lvl;
            seas[i % m] = gamma * (x - newLvl) + (1 - gamma) * oldS;
            lvl = newLvl;
        }
        if (want.Contains(n))
        {
            var f = new double[horizon];
            for (int h = 0; h < horizon; h++) f[h] = lvl + seas[(n + h) % m];
            outD[n] = f;
        }
        return (errN > 0 ? errSum / errN : double.PositiveInfinity, outD);
    }

    static Dictionary<int, double[]> HwLeads(double[] y)
    {
        int n = y.Length;
        var (_, fc) = HoltWinters(y, 24, HwAlpha, HwGamma, Enumerable.Range(0, (n + 23) / 24).Select(k => k * 24), 24 * LeadDays);
        var arr = Enumerable.Range(1, LeadDays).ToDictionary(L => L, _ => Enumerable.Repeat(double.NaN, n).ToArray());
        foreach (var (o, f) in fc)
            for (int L = 1; L <= LeadDays; L++)
            {
                int a = o + 24 * (L - 1), b = Math.Min(a + 24, n);
                if (a < n) Array.Copy(f, 24 * (L - 1), arr[L], a, b - a);
            }
        return arr;
    }

    static double Ns(DateTime t) => (double)((t.Ticks - DateTime.UnixEpoch.Ticks) * 100);

    /// <summary>The hourly forecast interpolated to each reading's time (hour centres); NaN where the hour has none.</summary>
    static double[] PredAtReadings(DateTime[] hours, double[] f, TrendData d)
    {
        var centers = hours.Select(h => Ns(h.AddMinutes(30))).ToArray();
        var okIdx = Enumerable.Range(0, f.Length).Where(i => double.IsFinite(f[i])).ToArray();
        var pred = Enumerable.Repeat(double.NaN, d.Count).ToArray();
        if (okIdx.Length < 2) return pred;
        var xp = okIdx.Select(i => centers[i]).ToArray(); var fp = okIdx.Select(i => f[i]).ToArray();
        for (int i = 0; i < d.Count; i++)
        {
            double t = Ns(d.Ts[i]);
            double p = Interp(t, xp, fp);
            int hi = (int)Math.Clamp(Math.Floor((t - centers[0] + 1.8e12) / 3.6e12), 0, f.Length - 1);
            pred[i] = double.IsFinite(f[hi]) ? p : double.NaN;
        }
        return pred;
    }

    static double[] ReadingErrors(DateTime[] hours, double[] f, TrendData d, HashSet<DateTime> days)
    {
        var pred = PredAtReadings(hours, f, d);
        if (Enumerable.Range(0, f.Length).Count(i => double.IsFinite(f[i])) < 2) return [];
        var e = new List<double>();
        for (int i = 0; i < d.Count; i++)
            if (days.Contains(d.Ts[i].Date)) { double x = Math.Abs(d.V[i] - pred[i]); if (double.IsFinite(x)) e.Add(x); }
        return e.ToArray();
    }

    static double[] DayErrors(double[] y, double[] f)
    {
        int nd = y.Length == 0 ? 0 : (y.Length - 1) / 24 + 1;
        var o = new double[nd];
        for (int dd = 0; dd < nd; dd++)
            o[dd] = Py.Mean(Enumerable.Range(dd * 24, Math.Min(24, y.Length - dd * 24)).Select(i => Math.Abs(y[i] - f[i])));
        return o;
    }

    static double[,] AdaptiveWeights(double[] y, double[][] base1, int k = WeightDays)
    {
        var errs = base1.Select(f => DayErrors(y, f)).ToArray();
        int nd = errs[0].Length, m = base1.Length;
        var w = new double[nd, m];
        for (int D = 0; D < nd; D++)
        {
            for (int j = 0; j < m; j++) w[D, j] = double.NaN;
            if (D < 1) continue;
            var mae = new double[m];
            for (int j = 0; j < m; j++) mae[j] = Py.Mean(Enumerable.Range(Math.Max(0, D - k), D - Math.Max(0, D - k)).Select(x => errs[j][x]));
            var ok = mae.Select(x => double.IsFinite(x) && x > 0).ToArray();
            if (!ok.Any(b => b)) continue;
            var inv = Enumerable.Range(0, m).Select(j => ok[j] ? 1.0 / (mae[j] * mae[j]) : 0.0).ToArray();
            double s = 0; foreach (var x in inv) s += x;
            for (int j = 0; j < m; j++) w[D, j] = inv[j] / s;
        }
        return w;
    }

    /// <summary>Weighted average of the parts by hour (weights per day), skipping missing values.</summary>
    static double[] Combine(double[][] parts, Func<int, int, double> weight)
    {
        int n = parts[0].Length;
        var o = new double[n];
        for (int i = 0; i < n; i++)
        {
            double num = 0, den = 0;
            for (int j = 0; j < parts.Length; j++)
            {
                double p = parts[j][i], wv = weight(i, j);
                if (double.IsFinite(p) && double.IsFinite(wv)) { num += p * wv; den += wv; }
            }
            o[i] = den > 0 ? num / den : double.NaN;
        }
        return o;
    }

    /// <summary>forecast_v2: the tested forecast, or null when there is too little history.</summary>
    public static (JsonObject? Fc, double[]? PredReadings) ForecastV2(TrendData d, double interval, string units = "")
    {
        if (!(interval > 0) || interval > 60) return (null, null);
        var (hours, y) = HourlySeries(d);
        int n = y.Length;
        var first = hours[0];
        var lastFull = d.Ts[^1].Date.AddDays(-1);
        int span = (int)(lastFull - first.Date).TotalDays;
        int win = span >= 7 * 13 ? 28 : span >= 7 * 7 ? 14 : 0;
        if (win == 0) return (null, null);
        var testDays = Enumerable.Range(0, win).Select(k => lastFull.AddDays(-(win - 1) + k)).ToList();
        int nb = span >= win + 90 + 35 ? 90 : span >= win + 56 + 35 ? 56 : win;
        var bandDays = Enumerable.Range(0, nb).Select(k => testDays[0].AddDays(-nb + k)).ToList();
        var testSet = testDays.ToHashSet(); var bandSet = bandDays.ToHashSet();
        var hw = HwLeads(y);
        double[][] Base(int L) => [Yesterday(y, L), WeekdayLevel(y, L, 1.0), hw[L]];
        var w = AdaptiveWeights(y, Base(1));
        int nd = w.GetLength(0);
        double[] Blended(int L) => Combine(Base(L), (i, j) =>
        {
            int D = i / 24 - (L - 1);
            return D >= 0 && i / 24 < nd ? w[D, j] : double.NaN;
        });
        var blend1 = Blended(1);
        var cands = new List<(string Name, double[] F)>();
        var b1 = Base(1);
        for (int j = 0; j < 3; j++) cands.Add((Names[j], b1[j]));
        cands.Add(("adaptive blend", blend1));
        var testErr = cands.ToDictionary(c => c.Name, c => ReadingErrors(hours, c.F, d, testSet));
        var te = testErr["adaptive blend"];
        if (te.Length < 50) return (null, null);
        var bandErr = ReadingErrors(hours, blend1, d, bandSet);
        double band = Quantile(bandErr.Length > 50 ? bandErr : te, RangeQ);
        double coverage = 100 * (te.Count(e => e <= band) / (double)te.Length);
        var naive = testErr["yesterday"];
        var monthlyRows = new JsonArray();
        var mrBlend = new List<double>(); var mrYest = new List<double>();
        for (int k = 5; k >= 0; k--)
        {
            var ms = new DateTime(lastFull.Year, lastFull.Month, 1).AddMonths(-k);
            var me = ms.AddMonths(1).AddDays(-1);
            var a = ms > first.Date.AddDays(35) ? ms : first.Date.AddDays(35);
            var b = me < lastFull ? me : lastFull;
            if (b < a) continue;
            var dd = Enumerable.Range(0, (int)(b - a).TotalDays + 1).Select(x => a.AddDays(x)).ToHashSet();
            var eb = ReadingErrors(hours, blend1, d, dd); var ey = ReadingErrors(hours, b1[0], d, dd);
            if (eb.Length > 50 && ey.Length > 50)
            {
                double rb = R(Py.Mean(eb))!.Value, ry = R(Py.Mean(ey))!.Value;
                mrBlend.Add(rb); mrYest.Add(ry);
                monthlyRows.Add(new JsonObject { ["month"] = MonthLabel(ms.Year, ms.Month), ["blend_error"] = rb, ["yesterday_error"] = ry });
            }
        }
        double sixB = mrBlend.Count > 0 ? Py.Mean(mrBlend) : double.NaN, sixY = mrYest.Count > 0 ? Py.Mean(mrYest) : double.NaN;
        var horizon = new JsonArray();
        var leadBands = new Dictionary<int, double>();
        for (int L = 1; L <= LeadDays; L++)
        {
            var f = Blended(L);
            var ebL = ReadingErrors(hours, f, d, bandSet); var ets = ReadingErrors(hours, f, d, testSet);
            if (ebL.Length > 50 && ets.Length > 50)
            {
                leadBands[L] = Quantile(ebL, RangeQ);
                horizon.Add(new JsonObject
                {
                    ["day"] = L, ["typical_error"] = J(R(Py.Mean(ets))), ["range_plus_minus"] = J(R(leadBands[L])),
                    ["coverage_pct"] = J(R(100 * (ets.Count(e => e <= leadBands[L]) / (double)ets.Length), 1)),
                });
            }
        }
        // ---- forecast from the end of the data
        var end = d.Ts[^1];
        var start = TrendInsights.FloorHour(end.AddHours(1));
        var fut = Enumerable.Range(0, 24 * LeadDays).Select(k => start.AddHours(k)).ToArray();
        var ext = hours.ToList();
        for (var t = hours[^1].AddHours(1); t <= fut[^1]; t = t.AddHours(1)) ext.Add(t);
        var extIndex = new Dictionary<DateTime, int>();
        for (int i = 0; i < ext.Count; i++) extIndex[ext[i]] = i;
        var yk = y.Concat(Enumerable.Repeat(double.NaN, ext.Count - n)).ToArray();
        var endFloor = TrendInsights.FloorHour(end);
        for (int i = 0; i < ext.Count; i++) if (ext[i] > endFloor) yk[i] = double.NaN;
        var pos = fut.Select(t => extIndex[t]).ToArray();
        var known = Enumerable.Range(0, yk.Length).Where(i => double.IsFinite(yk[i])).ToList();
        int iEnd = known[^1] + 1;
        var last24 = new Dictionary<int, double>();
        foreach (var i in known.Skip(Math.Max(0, known.Count - 24))) last24[ext[i].Hour] = yk[i];
        var fY = fut.Select(t => last24.TryGetValue(t.Hour, out var v) ? v : double.NaN).ToArray();
        double WkAt(DateTime t)
        {
            var vals = new List<double>();
            for (int j = 1; j <= 5; j++)
            {
                if (extIndex.TryGetValue(t.AddDays(-7 * j), out int i) && double.IsFinite(yk[i])) vals.Add(yk[i]);
                if (vals.Count == 4) break;
            }
            return vals.Count >= 2 ? Py.Median(vals) : double.NaN;
        }
        var fW = fut.Select(WkAt).ToArray();
        var lastDay = known.Where(i => ext[i] > end.AddDays(-1)).ToList();
        double gap = Py.Mean(lastDay.Select(i => yk[i] - WkAt(ext[i])));
        for (int i = 0; i < fW.Length; i++) fW[i] += double.IsFinite(gap) ? gap : 0.0;
        var (_, hfc) = HoltWinters(yk[..iEnd], 24, HwAlpha, HwGamma, [iEnd], pos[^1] - iEnd + 1);
        hfc.TryGetValue(iEnd, out var fh);
        var fH = pos.Select(p => fh is not null && p - iEnd >= 0 && p - iEnd < fh.Length ? fh[p - iEnd] : double.NaN).ToArray();
        int wRow = nd - 1;
        bool RowFinite(int D) => Enumerable.Range(0, 3).All(j => double.IsFinite(w[D, j]));
        if (!RowFinite(wRow)) wRow = Enumerable.Range(0, nd).Last(RowFinite);
        var futV = Combine([fY, fW, fH], (_, j) => w[wRow, j]);
        var nxt = new JsonArray();
        for (int k = 0; k < 24; k++)
            if (double.IsFinite(futV[k]))
                nxt.Add(new JsonObject
                {
                    ["time"] = fut[k].ToString("yyyy-MM-dd HH:00", Inv), ["expected"] = J(R(futV[k])),
                    ["low"] = J(R(futV[k] - band)), ["high"] = J(R(futV[k] + band)),
                });
        var week = new JsonArray();
        for (int L = 1; L <= LeadDays; L++)
        {
            var seg = futV.Skip(24 * (L - 1)).Take(24).Where(double.IsFinite).ToArray();
            if (seg.Length == 0) continue;
            week.Add(new JsonObject
            {
                ["day"] = L, ["from"] = fut[24 * (L - 1)].ToString("yyyy-MM-dd HH:00", Inv), ["average"] = J(R(Py.Mean(seg))),
                ["low"] = J(R(seg.Min())), ["high"] = J(R(seg.Max())), ["range_plus_minus"] = J(R(leadBands.GetValueOrDefault(L, band))),
            });
        }
        var methodsError = new JsonObject();
        foreach (var (k, v) in testErr) if (v.Length > 0) methodsError[k] = J(R(Py.Mean(v)));
        var weightsNow = new JsonObject();
        for (int j = 0; j < 3; j++) weightsNow[Names[j]] = J(R(w[wRow, j], 2));
        var fc = new JsonObject
        {
            ["available"] = true, ["engine"] = "tested", ["method"] = "adaptive blend",
            ["typical_error"] = J(R(Py.Mean(te))), ["range_plus_minus"] = J(R(band)),
            ["methods_error"] = methodsError, ["weights_now"] = weightsNow,
            ["backtest"] = new JsonObject
            {
                ["test_days"] = testDays.Count, ["test_from"] = testDays[0].ToString("yyyy-MM-dd", Inv), ["test_to"] = testDays[^1].ToString("yyyy-MM-dd", Inv),
                ["range_days"] = bandDays.Count, ["coverage_pct"] = J(R(coverage, 1)), ["target_pct"] = (int)(RangeQ * 100),
                ["naive_error"] = naive.Length > 0 ? J(R(Py.Mean(naive))) : null,
                ["improvement_pct"] = naive.Length > 0 ? J(R(100 * (1 - Py.Mean(te) / Py.Mean(naive)), 1)) : null,
                ["six_months_error"] = J(R(sixB)), ["six_months_naive_error"] = J(R(sixY)),
                ["six_months_improvement_pct"] = double.IsFinite(sixY) && sixY > 0 ? J(R(100 * (1 - sixB / sixY), 1)) : null,
                ["monthly"] = monthlyRows,
            },
            ["settings"] = new JsonObject
            {
                ["weight_days"] = WeightDays,
                ["seasonal_smoothing"] = new JsonObject { ["alpha"] = HwAlpha, ["gamma"] = HwGamma, ["season_hours"] = 24 },
            },
            ["horizon"] = horizon, ["week"] = week, ["next"] = nxt, ["units"] = units,
        };
        return (fc, PredAtReadings(hours, blend1, d));
    }

    /// <summary>describe(fc, u): one paragraph on how the forecast is made and how good it is.</summary>
    public static string Describe(JsonObject fc, string u = "")
    {
        if (fc["available"]?.GetValue<bool>() != true) return fc["reason"]?.ToString() ?? "Not enough history for a forecast.";
        string N(JsonNode? x) => x is null ? "None" : x.GetValueKind() == System.Text.Json.JsonValueKind.Number ? Py.FloatRepr(x.GetValue<double>()) : x.ToString();
        if (fc["engine"]?.ToString() == "tested")
        {
            var bt = fc["backtest"] as JsonObject ?? [];
            string txt = "Adaptive blend of three methods (same hour yesterday, same weekday + level, seasonal smoothing), " +
                         $"weighted every day by how accurate each was over the previous {fc["settings"]?["weight_days"] ?? 7} days. " +
                         $"Tested on the last {bt["test_days"]} days ({bt["test_from"]} to {bt["test_to"]}): typical error " +
                         $"{N(fc["typical_error"])}{u}";
            if (bt["naive_error"] is not null && bt["improvement_pct"] is not null)
                txt += $" against {N(bt["naive_error"])}{u} for 'same hour yesterday' alone ({SignedG(bt["improvement_pct"]!.GetValue<double>())}% better)";
            if (bt["six_months_improvement_pct"] is not null)
                txt += $"; over the last 6 months {SignedG(bt["six_months_improvement_pct"]!.GetValue<double>())}% better";
            txt += $". Expected range ±{N(fc["range_plus_minus"])}{u} (98% of the errors in the {bt["range_days"]} days before the test) " +
                   $"held {N(bt["coverage_pct"])}% of the test readings.";
            return txt.Replace("+-", "-");
        }
        return $"Method: {fc["method"]} - the method with the smallest error over the last 28 days (typical error " +
               $"{N(fc["typical_error"])}{u}). Expected range ±{N(fc["range_plus_minus"])}{u}, which held 98% of the last 28 days.";
    }
}
