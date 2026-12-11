using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Reports.Ooxml;

namespace TitaniumAnalytics.Reports;

/// <summary>The report charts, as native Office charts (the Python app draws the same ones with matplotlib).</summary>
public static class ReportCharts
{
    public const string ReferenceColor = "FF1A1A";
    public static readonly string[] SeriesColors = ["1F6FEB", "0CA678", "F08C00", "D6336C", "7048E8", "0B7285"];
    public static readonly (string State, string Color)[] StateColors =
    [
        ("Extreme triggered", "B5316B"), ("Extreme/elevated", "B5316B"), ("Persistent", "C9860A"),
        ("Confirmed/Materialized Shift", "C0392B"), ("Persistence ends", "7B8794"),
    ];

    /// <summary>series_blocks: [(start, end, label, colour)] for an "All sites" table, else empty.</summary>
    public static List<(int A, int B, string Label, string Color)> SeriesBlocks(AnalysisTable t, int colorOffset = 0)
    {
        var groups = t.SeriesGroups;
        var outList = new List<(int, int, string, string)>();
        if (groups is not { Count: > 0 } || groups.Sum(g => g.RowCount) != t.Count) return outList;
        int at = 0;
        for (int k = 0; k < groups.Count; k++)
        {
            var g = groups[k];
            string sid = g.SensorId ?? "";
            var parts = new[] { g.Group ?? "", sid.Length > 0 && !sid.EndsWith("IDs") ? $"SensorID {sid}" : sid }.Where(x => x.Length > 0);
            string label = string.Join(" · ", parts);
            outList.Add((at, at + g.RowCount, label.Length > 0 ? label : $"Series {k + 1}", SeriesColors[(k + colorOffset) % SeriesColors.Length]));
            at += g.RowCount;
        }
        return outList;
    }

    static string Unit(string s) => s.Contains('[') ? s[(s.LastIndexOf('[') + 1)..].TrimEnd(']').Trim().ToLowerInvariant() : "";

    /// <summary>reference_series: the outside temperature (short gaps bridged) and whether it shares the value's units.</summary>
    public static (string Label, double[] Values, bool Same)? ReferenceSeries(AnalysisTable t, string valueLabel)
    {
        var r = t.Reference;
        if (r is null || r.Values.Count != t.Count) return null;
        var v = r.Values.Select(x => x is { } d && double.IsFinite(d) ? d : double.NaN).ToArray();
        if (v.Count(double.IsFinite) < 2) return null;
        var blocks = SeriesBlocks(t);
        if (blocks.Count == 0) blocks = [(0, t.Count, "", "")];
        foreach (var (a, b, _, _) in blocks) InterpolateInside(v, a, b, 8);
        string ru = Unit(r.Label), vu = Unit(valueLabel);
        return (r.Label.Trim(), v, ru.Length == 0 || vu.Length == 0 || ru == vu);
    }

    /// <summary>pandas interpolate(limit=n, limit_area="inside") on v[a..b): fills at most n readings of each inner gap.</summary>
    public static void InterpolateInside(double[] v, int a, int b, int limit)
    {
        int prev = -1;
        for (int i = a; i < b; i++)
        {
            if (!double.IsFinite(v[i])) continue;
            if (prev >= 0 && i - prev > 1)
                for (int j = prev + 1; j < i && j - prev <= limit; j++)
                    v[j] = v[prev] + (v[i] - v[prev]) * (j - prev) / (i - prev);
            prev = i;
        }
    }

    /// <summary>render_chart_png: readings (one colour per site / sensor), limits, outside temperature and the flagged points.</summary>
    /// <summary>A value axis from just below the lowest to just above the highest value, on round numbers.</summary>
    public static (double, double)? NiceRange(IEnumerable<double?> values, double pad = 0.05)
    {
        var f = values.Where(v => v is { } x && double.IsFinite(x)).Select(v => v!.Value).ToList();
        if (f.Count == 0) return null;
        double lo = f.Min(), hi = f.Max(), p = (hi - lo) * pad;
        if (p == 0) p = Math.Max(Math.Abs(hi) * 0.05, 1);
        double step = NiceStep((hi - lo + 2 * p) / 6);
        return (Math.Floor((lo - p) / step) * step, Math.Ceiling((hi + p) / step) * step);
    }

    public static double NiceStep(double raw)
    {
        if (!(raw > 0) || !double.IsFinite(raw)) return 1;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        return new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * mag).First(st => st >= raw * 0.999);
    }

    /// <summary>short_series_names: the site, with the start of the SensorID where two series share a site.</summary>
    public static List<string> ShortSeriesNames(IReadOnlyList<string> labels)
    {
        var sites = labels.Select(x => x.Split(" · ")[0]).ToList();
        return labels.Select((lab, i) =>
        {
            int at = lab.IndexOf("SensorID ", StringComparison.Ordinal);
            string sid = at >= 0 ? lab[(at + 9)..] : "";
            return sites.Count(x => x == sites[i]) > 1 && sid.Length > 0 ? $"{sites[i]} ({sid[..Math.Min(8, sid.Length)]})" : sites[i];
        }).ToList();
    }

    public static ChartSpec AnalysisChart(AnalysisTable t, string valueLabel, ExtremeParams ext, double widthIn = 6.5, double heightIn = 4.3, int colorOffset = 0)
    {
        bool isDate = t.Timestamp.IsDateTime;
        double[] x = new double[t.Count];
        for (int i = 0; i < t.Count; i++)
            x[i] = isDate ? (t.Timestamp.Times![i] is { } d ? d.ToOADate() : double.NaN) : i;
        var spec = new ChartSpec
        {
            Kind = ChartKind.TimeScatter, XIsDate = isDate, WidthIn = widthIn, HeightIn = heightIn,
            Title = $"Extreme / Persistence Detection ({ext.BaselineMethod}, W={ext.Window}, Kₑ={Core.Util.Py.FloatRepr(ext.KE)}, Kₚ={Core.Util.Py.FloatRepr(ext.KP)}, Nₘ={ext.NM})",
            ValueAxisTitle = valueLabel,
        };

        ChartSeries Make(string name, int a, int b, Func<int, double> y, string color, bool markers = false, bool dashed = false, double w = 1.25,
                         bool secondary = false, Func<int, bool>? keep = null, bool inLegend = true)
        {
            var idx = new List<int>();
            for (int i = a; i < b; i++)
                if (double.IsFinite(x[i]) && (keep is null || keep(i))) idx.Add(i);
            if (!markers) idx = Thin(idx, y, MaxLinePoints);
            var ys = idx.Select(i => y(i)).Select(v => double.IsFinite(v) ? (double?)v : null).ToList();
            return new ChartSeries { Name = name, X = idx.Select(i => x[i]).ToList(), Values = ys, Color = color, Markers = markers,
                                     Dashed = dashed, LineWidthPt = w, SecondaryAxis = secondary, InLegend = inLegend };
        }

        var blocks = SeriesBlocks(t, colorOffset);
        bool single = blocks.Count == 0;
        if (single) blocks = [(0, t.Count, valueLabel, "2F6FED")];
        bool band = t.UpperLimit.Any(double.IsFinite);
        for (int k = 0; k < blocks.Count; k++)
        {
            var (a, b, label, color) = blocks[k];
            spec.Series.Add(Make(label, a, b, i => t.Value[i], color, w: single ? 1.5 : 1.2));
            if (band)
            {
                spec.Series.Add(Make(k == 0 ? "Upper/Lower limit" : $"Upper limit {k + 1}", a, b, i => t.UpperLimit[i], "E0A39C", dashed: true, w: 1, inLegend: k == 0));
                spec.Series.Add(Make(k == 0 ? "Lower limit" : $"Lower limit {k + 1}", a, b, i => t.LowerLimit[i], "E0A39C", dashed: true, w: 1, inLegend: false));
            }
        }
        var shortNames = ShortSeriesNames(blocks.Select(bk => bk.Label).ToList());
        if (ReferenceSeries(t, valueLabel) is { } rf)
            for (int k = 0; k < blocks.Count; k++)
            {
                var (a, b, label, _) = blocks[k];
                spec.Series.Add(Make(blocks.Count > 1 ? $"Outside temp - {shortNames[k]}" : $"Outside temp ({rf.Label})",
                                     a, b, i => rf.Values[i], ReferenceColor, dashed: k % 2 == 1, w: 1.7, secondary: !rf.Same));
            }
        foreach (var (state, color) in StateColors)
        {
            if (!t.State.Contains(state)) continue;
            spec.Series.Add(Make(state, 0, t.Count, i => t.Value[i], color, markers: true, keep: i => t.State[i] == state));
        }
        static (double, double)? Span(IEnumerable<double> v, double pad)
        {
            var f = v.Where(double.IsFinite).ToList();
            if (f.Count == 0) return null;
            double lo = f.Min(), hi = f.Max(), p = (hi - lo) * pad;
            if (p == 0) p = Math.Max(Math.Abs(hi) * 0.05, 1);
            if (pad < 0.02) return (lo - p, hi + p);                    // time axis: as it is
            double step = NiceStep((hi - lo + 2 * p) / 6);              // value axis: round numbers
            return (Math.Floor((lo - p) / step) * step, Math.Ceiling((hi + p) / step) * step);
        }
        IEnumerable<double> Ys(bool secondary) => spec.Series.Where(s => s.SecondaryAxis == secondary).SelectMany(s => s.Values).Where(v => v.HasValue).Select(v => v!.Value);
        bool sec = spec.Series.Any(s => s.SecondaryAxis);
        var xr = Span(spec.Series.SelectMany(s => s.X!), 0.01);
        var yr = Span(Ys(false), 0.05);
        // flagged points: one dot per spot of the drawn chart is enough (thousands of overlapping dots make the file
        // heavy and some viewers then skip the lines)
        if (xr is { } xx && yr is { } yy)
        {
            double gx = widthIn * 60 / (xx.Item2 - xx.Item1), gy = heightIn * 60 / (yy.Item2 - yy.Item1);
            for (int k = 0; k < spec.Series.Count; k++)
            {
                var m = spec.Series[k];
                if (!m.Markers || m.X!.Count < 400) continue;
                var spots = new HashSet<(long, long)>();
                var keep = Enumerable.Range(0, m.X.Count)
                    .Where(i => m.Values[i] is { } v && spots.Add(((long)Math.Floor((m.X[i] - xx.Item1) * gx), (long)Math.Floor((v - yy.Item1) * gy)))).ToList();
                spec.Series[k] = m with { X = keep.Select(i => m.X[i]).ToList(), Values = keep.Select(i => m.Values[i]).ToList() };
            }
        }
        // LibreOffice stops drawing the lines of a scatter chart when a later series has more points than the first:
        // keep every series at most as long as the first one (an even spread of its points)
        int cap = Math.Max(spec.Series.Count > 0 ? spec.Series[0].X!.Count : 0, 2);
        for (int k = 1; k < spec.Series.Count; k++)
        {
            var m = spec.Series[k];
            if (m.X!.Count <= cap) continue;
            var pick = Enumerable.Range(0, cap).Select(j => (int)((long)j * m.X.Count / cap)).ToList();
            spec.Series[k] = m with { X = pick.Select(i => m.X[i]).ToList(), Values = pick.Select(i => m.Values[i]).ToList() };
        }
        return spec with
        {
            SecondaryAxisTitle = sec ? t.Reference?.Label : null,
            XRange = xr,
            YRange = yr,
            Y2Range = sec ? Span(Ys(true), 0.05) : null,
            LegendPosition = "b",
        };
    }

    /// <summary>Most points of one line on a chart: longer lines keep the lowest and highest reading of each stretch,
    /// so peaks still show and the Word file stays small.</summary>
    public const int MaxLinePoints = 3000;

    public static List<int> Thin(List<int> idx, Func<int, double> y, int max)
    {
        if (idx.Count <= max) return idx;
        int buckets = max / 2;
        var outList = new List<int>(max + 2);
        for (int b = 0; b < buckets; b++)
        {
            int s0 = (int)((long)idx.Count * b / buckets), s1 = (int)((long)idx.Count * (b + 1) / buckets);
            int lo = -1, hi = -1;
            for (int j = s0; j < s1; j++)
            {
                double v = y(idx[j]);
                if (!double.IsFinite(v)) { if (lo < 0) { lo = j; hi = j; } continue; }
                if (lo < 0 || !double.IsFinite(y(idx[lo])) || v < y(idx[lo])) lo = j;
                if (hi < 0 || !double.IsFinite(y(idx[hi])) || v > y(idx[hi])) hi = j;
            }
            if (lo < 0) continue;
            outList.Add(idx[Math.Min(lo, hi)]);
            if (hi != lo) outList.Add(idx[Math.Max(lo, hi)]);
        }
        return outList;
    }

    /// <summary>_chart_monthly of app_evaluation.py: daytime / night averages and swings per day (two charts), or the monthly average.</summary>
    public static List<ChartSpec> Monthly(JsonObject ins, string units)
    {
        var rows = Pj.Objs(ins, "monthly").ToList();
        if (rows.Count < 2) return [];
        var lab = rows.Select(r => Pj.S(r["month"])).ToList();
        if (Pj.Truthy(ins["daily_data"]))
            return [new ChartSpec
            {
                Kind = ChartKind.Line, Title = "Monthly average", Categories = lab, ValueAxisTitle = units, HeightIn = 2.6,
                Series = [new ChartSeries { Name = "Average", Values = rows.Select(r => Pj.D(r["average"])).ToList(), Color = "2A78D6", Markers = true }],
            }];
        return
        [
            new ChartSpec
            {
                Kind = ChartKind.Line, Title = "Monthly daytime and night average", Categories = lab, ValueAxisTitle = units, HeightIn = 2.6,
                Series =
                [
                    new ChartSeries { Name = "Daytime (12-18 h)", Values = rows.Select(r => Pj.D(r["daytime"])).ToList(), Color = "EB6834", Markers = true },
                    new ChartSeries { Name = "Night (23-7 h)", Values = rows.Select(r => Pj.D(r["night"])).ToList(), Color = "2A78D6", Markers = true },
                ],
            },
            new ChartSpec
            {
                Kind = ChartKind.Column, Title = "Up/down swings per day", Categories = lab, ValueAxisTitle = "per day", HeightIn = 2.2,
                Series = [new ChartSeries { Name = "Swings / day", Values = rows.Select(r => (double?)(Pj.D(r["swings_per_day"]) ?? 0)).ToList(), Color = "7BAAF7" }],
            },
        ];
    }

    /// <summary>_chart_forecast: average next-day error of each method (the chosen one darker).</summary>
    public static ChartSpec? ForecastErrors(JsonObject fc, string units)
    {
        if (fc["methods_error"] is not JsonObject errs || errs.Count == 0) return null;
        var names = errs.Select(kv => kv.Key).ToList();
        string method = Pj.S(fc["method"]);
        return new ChartSpec
        {
            Kind = ChartKind.BarHorizontal, Title = "Next-day forecast error on this data (last 28 days)", Categories = names,
            ValueAxisTitle = units.Length > 0 ? $"Average next-day error ({units})" : "Average next-day error",
            DataLabels = true, DataLabelFormat = units.Length > 0 ? $"0.00\"{units.Replace("\"", "")}\"" : "0.00",
            WidthIn = 5.8, HeightIn = 0.7 + 0.4 * names.Count, Legend = false,
            Series = [new ChartSeries
            {
                Name = "Error", Values = names.Select(k => Pj.D(errs[k])).ToList(), Color = "7BAAF7",
                PointColors = names.Select(k => k == method ? "2A78D6" : "7BAAF7").ToList(),
            }],
        };
    }
}
