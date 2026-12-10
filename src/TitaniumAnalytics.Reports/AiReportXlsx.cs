using System.Globalization;
using System.Text.Json.Nodes;
using TitaniumAnalytics.AI;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Reports.Ooxml;
using static TitaniumAnalytics.Reports.Pj;

namespace TitaniumAnalytics.Reports;

/// <summary>
/// report_xlsx.build_xlsx_report: the Excel results report. Tabs: Summary, AI review, Dashboard, Trends, Guide,
/// Data gaps, one tab per month, Events, Daily overview, Monthly metrics, Column descriptor, Data.
/// Every figure is written as a value (no formulas); charts are native Excel charts.
/// </summary>
public static class AiReportXlsx
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const string NAVY = "131357", ACC = "382BEE", GRAY = "F3F3F3", YEL = "FFD966", FH = "A4C2F4", FB = "C9DAF8", REC = "FFF2CC", LAB = "D9D9D9", LINK = "1155CC", NOTE = "5D6975";
    const int DATA_HDR = 8, DATA_ROW0 = 9;
    const string BLUE = "2A78D6", ORANGE = "EB6834", AQUA = "1BAF7A";
    static readonly string[] SEQ = ["F4F8FD", "CDE2FB", "9EC5F4", "6DA7EC", "3987E5", "256ABF", "184F95", "0D366B"];

    // ------------------------------------------------------------------ styles
    sealed record Look(double Sz = 10, bool B = false, string Color = "000000", bool U = false, bool I = false);
    static Look F(double sz = 10, bool b = false, string color = "000000", bool u = false, bool i = false) => new(sz, b, color, u, i);
    enum Al { None, Wrap, Mid, Right }
    enum Bd { None, Box, Bot }

    static void Put(XSheet ws, string a1, object? v, Look? font = null, string? fill = null, Al al = Al.None, string? fmt = null, Bd bd = Bd.None, string? link = null)
    {
        var (r, c) = XSheet.Parse(a1);
        Put(ws, r, c, v, font, fill, al, fmt, bd, link);
    }

    /// <summary>put(): font always set; fill, alignment, format and border only when given (others kept).</summary>
    static void Put(XSheet ws, int r, int c, object? v, Look? font = null, string? fill = null, Al al = Al.None, string? fmt = null, Bd bd = Bd.None, string? link = null)
    {
        var old = ws.GetStyle(r, c) ?? XStyle.Default;
        var f = font ?? (link is not null ? F(10, color: LINK, u: true) : F());
        var st = old with { Font = "Arial", Size = f.Sz, Bold = f.B, Italic = f.I, Underline = f.U, Color = f.Color };
        if (fill is not null) st = st with { Fill = fill };
        if (al == Al.Wrap) st = st with { Wrap = true, Vertical = "top", Horizontal = null };
        else if (al == Al.Mid) st = st with { Wrap = false, Vertical = "center", Horizontal = null };
        else if (al == Al.Right) st = st with { Wrap = false, Vertical = "center", Horizontal = "right" };
        if (fmt is not null) st = st with { NumberFormat = fmt };
        if (bd == Bd.Box) st = st with { Box = "D0D0D0", Bottom = null };
        else if (bd == Bd.Bot) st = st with { Bottom = "BFBFBF", Box = null };
        ws.Set(r, c, Clean(v), st);
        if (link is not null) ws.Link(r, c, link.TrimStart('#'));
    }

    static object? Clean(object? v) => v switch
    {
        double d when !double.IsFinite(d) => null,
        string { Length: 0 } => null,
        _ => v,
    };

    static void Band(XSheet ws, int row, int c1, int c2, string color)
    {
        for (int c = c1; c <= c2; c++)
        {
            var old = ws.GetStyle(row, c) ?? XStyle.Default;
            ws.Set(row, c, ws.Get(row, c), old with { Fill = color });
        }
    }

    static void Fill(XSheet ws, string a1, string color)
    {
        var (r, c) = XSheet.Parse(a1);
        Band(ws, r, c, c, color);
    }

    static void TitleBar(XSheet ws, string text, string right, int lastCol)
    {
        for (int r = 1; r <= 3; r++) Band(ws, r, 2, lastCol, NAVY);
        Put(ws, "B2", text, F(18, true, "FFFFFF"), NAVY, Al.Mid);
        Put(ws, 2, lastCol - 1, right, F(10, false, "FFFFFF"), NAVY, Al.Right);
        Band(ws, 4, 2, lastCol, ACC);
        ws.Height(2, 30);
        ws.Height(4, 4);
    }

    static string LinkTo(string sheet, string cell = "A1") => $"#'{sheet}'!{cell}";

    static void DataTab(XSheet ws, string title, string note, int lastCol, string gen)
    {
        TitleBar(ws, title, $"Report generated: {gen}", lastCol);
        Put(ws, "B5", "< Back to summary worksheet", link: LinkTo("Summary"));
        Put(ws, "B6", note, F(10, i: true, color: NOTE));
        ws.Width("A", 3.6);
    }

    static void HeaderRow(XSheet ws, int row, int col0, IReadOnlyList<string> heads, bool dark = true, double? width = null)
    {
        for (int i = 0; i < heads.Count; i++)
        {
            Put(ws, row, col0 + i, heads[i], F(10, true, dark ? "FFFFFF" : "000000"), dark ? NAVY : LAB, Al.Wrap, bd: Bd.Box);
            if (width is { } w) ws.Width(col0 + i, w);
        }
    }

    static string L(int col) => ChartSpec.Letters(col - 1);

    // ------------------------------------------------------------------ data preparation (normalize)
    sealed class Reading
    {
        public DateTime T; public double V; public bool Ext, MatExt, Conf, Abn, MatChg;
        public double Z, Score, MeanZ, PCount, FCount, Lo, Up, Ma, Sd, Roc, RocZ;
        public DateTime? EvStart, EvEnd; public string Dir = "none", State = "Normal", Dn = "";
        public int MK; public DateTime Date; public int FileRow; public int K;
    }

    static List<Reading> Normalize(ResultsFile rf)
    {
        var d = new List<Reading>(rf.Rows.Length);
        var dnCol = rf.Col("Day/Night");
        bool dnAllMissing = dnCol is null || rf.Rows.All(r => Py.IsBlank(dnCol.Values[r]));
        for (int k = 0; k < rf.Rows.Length; k++)
        {
            var t = rf.Times[k];
            d.Add(new Reading
            {
                T = t, V = rf.Num("Value", k), Ext = rf.Flag("ExtremeFlag", k), MatExt = rf.Flag("MaterialExtremeFlag", k), Conf = rf.Flag("ConfirmedShiftFlag", k),
                Abn = rf.Flag("AbnormalChangeFlag", k), MatChg = rf.Flag("MaterialChangeFlag", k),
                Z = rf.Num("ZScore", k), Score = rf.Num("MaterialityScore", k), MeanZ = rf.Num("MeanZ_event", k), PCount = rf.Num("PersistenceCount", k),
                FCount = rf.Num("FrequencyCount", k), Lo = rf.Num("LowerLimit", k), Up = rf.Num("UpperLimit", k), Ma = rf.Num("MovingAverage", k),
                Sd = rf.Num("RollingStdDev", k), Roc = rf.Num("ROC", k), RocZ = rf.Num("ROC_ZScore", k),
                EvStart = rf.Time("EventStartTime", k), EvEnd = rf.Time("EventEndTime", k),
                Dir = rf.Text("ExtremeDirection", k, "none"), State = rf.Text("State", k, "Normal"),
                Dn = dnAllMissing ? (t.Hour >= 7 && t.Hour < 19 ? "Day" : "Night") : rf.Text("Day/Night", k, ""),
                MK = t.Year * 100 + t.Month, Date = t.Date, FileRow = rf.Rows[k], K = k,
            });
        }
        return d;
    }

    static readonly Dictionary<string, int> StateRank = new() { ["Extreme triggered"] = 1, ["Extreme/elevated"] = 2, ["Persistent"] = 3, ["Confirmed/Materialized Shift"] = 4 };
    static string ActionFor(string state) => state == "Confirmed/Materialized Shift" ? "Investigate" : state == "Persistent" ? "Review" : "Monitor";

    sealed record Ev(DateTime Start, DateTime End, double Hours, string Dir, double Peak, double? MaxZ, double? MeanZ, string State, double Score, string Dn, int MK, int Row);
    sealed record Gap(DateTime Frm, DateTime To, double Hours, int MK, string Dn);

    static List<Ev> FindEvents(List<Reading> d, double ivl)
    {
        var outList = new List<Ev>();
        var groups = Enumerable.Range(0, d.Count).Where(i => d[i].EvStart is not null).GroupBy(i => d[i].EvStart!.Value).OrderBy(g => g.Key);
        foreach (var g in groups)
        {
            var idx = g.ToList();
            string best = idx.Select((i, o) => (S: d[i].State, R: StateRank.GetValueOrDefault(d[i].State, 0), O: o)).OrderByDescending(x => x.R).ThenBy(x => x.O).First().S;
            var dirs = idx.Where(i => d[i].Dir != "none").GroupBy(i => d[i].Dir).Select(x => (Dir: x.Key, N: x.Count())).OrderByDescending(x => x.N).ThenBy(x => x.Dir, StringComparer.Ordinal).ToList();
            string dr = dirs.Count > 0 ? dirs[0].Dir : "none";
            DateTime a0 = idx.Min(i => d[i].T), a1 = idx.Max(i => d[i].T);
            var vals = idx.Select(i => d[i].V).Where(double.IsFinite).ToList();
            var zs = idx.Select(i => Math.Abs(d[i].Z)).Where(double.IsFinite).ToList();
            var mz = idx.Select(i => d[i].MeanZ).Where(double.IsFinite).ToList();
            var sc = idx.Select(i => d[i].Score).Where(double.IsFinite).ToList();
            int first = idx[0];
            outList.Add(new Ev(a0, a1, (a1 - a0).TotalSeconds / 3600 + ivl / 60, dr, dr == "lower" ? vals.Min() : vals.Max(),
                               zs.Count > 0 ? zs.Max() : null, mz.Count > 0 ? mz[^1] : null, best, sc.Count > 0 ? sc.Max() : 0.0,
                               d[first].Dn, d[first].MK, first + DATA_ROW0));
        }
        return outList;
    }

    static List<Gap> FindGaps(List<Reading> d, double ivl)
    {
        var g = new List<Gap>();
        for (int i = 1; i < d.Count; i++)
        {
            double step = (d[i].T - d[i - 1].T).TotalMinutes;
            if (step > 3 * ivl) g.Add(new Gap(d[i - 1].T, d[i].T, step / 60, d[i - 1].MK, d[i - 1].Dn));
        }
        return g;
    }

    /// <summary>One month's figures (monthly_table); also used for "All" (all_row) and day / night (dn_stats).</summary>
    sealed class Month : Dictionary<string, double> { public string Label = ""; }

    static double NanMean(IEnumerable<double> x) { var l = x.Where(double.IsFinite).ToList(); return l.Count == 0 ? double.NaN : Py.Mean(l); }
    static double NanMin(IEnumerable<double> x) { var l = x.Where(double.IsFinite).ToList(); return l.Count == 0 ? double.NaN : l.Min(); }
    static double NanMax(IEnumerable<double> x) { var l = x.Where(double.IsFinite).ToList(); return l.Count == 0 ? double.NaN : l.Max(); }

    static Dictionary<int, Month> MonthlyTable(List<Reading> d, List<Ev> ev, List<Gap> gaps, double ivl)
    {
        var mt = new Dictionary<int, Month>();
        foreach (var g in d.GroupBy(r => r.MK).OrderBy(g => g.Key))
        {
            var s = g.ToList();
            var m = new Month();
            double n = s.Count;
            m["Readings"] = n;
            m["Days with data"] = s.Select(r => r.Date).Distinct().Count();
            m["Mean value"] = NanMean(s.Select(r => r.V));
            m["Min value"] = NanMin(s.Select(r => r.V));
            m["Max value"] = NanMax(s.Select(r => r.V));
            m["Extreme readings"] = s.Count(r => r.Ext);
            m["Extreme share"] = m["Extreme readings"] / n;
            m["Upper extremes"] = s.Count(r => r.Dir == "upper");
            m["Lower extremes"] = s.Count(r => r.Dir == "lower");
            m["Persistent periods"] = s.Count(r => r.State == "Persistent");
            m["Confirmed shift periods"] = s.Count(r => r.Conf);
            m["Sustained deviation (h)"] = (m["Persistent periods"] + m["Confirmed shift periods"]) * ivl / 60;
            m["Confirmed share"] = m["Confirmed shift periods"] / n;
            m["Abnormal changes"] = s.Count(r => r.Abn);
            m["Material changes"] = s.Count(r => r.MatChg);
            m["Material changes per day"] = m["Material changes"] / m["Days with data"];
            m["Mean materiality score"] = NanMean(s.Select(r => r.Score));
            m["Max materiality score"] = NanMax(s.Select(r => r.Score));
            m["Max |Z|"] = NanMax(s.Select(r => Math.Abs(r.Z)));
            m["Events"] = ev.Count(e => e.MK == g.Key);
            m["Data gap hours"] = gaps.Where(x => x.MK == g.Key).Sum(x => x.Hours);
            foreach (var a in new[] { "Investigate", "Review", "Monitor" }) m[a] = ev.Count(e => e.MK == g.Key && ActionFor(e.State) == a);
            foreach (var (dr, dn) in new[] { ("upper", "Day"), ("upper", "Night"), ("lower", "Day"), ("lower", "Night") })
                m[$"{char.ToUpperInvariant(dr[0])}{dr[1..]} – {dn}"] = s.Count(r => r.Dir == dr && r.Dn == dn);
            m.Label = new DateTime(g.Key / 100, g.Key % 100, 1).ToString("MMM yyyy", Inv);
            mt[g.Key] = m;
        }
        foreach (var (col, b) in new[] { ("Rank: extreme share", "Extreme share"), ("Rank: sustained (h)", "Sustained deviation (h)"),
                                         ("Rank: material changes/day", "Material changes per day"), ("Rank: mean materiality", "Mean materiality score") })
            foreach (var m in mt.Values)
                m[col] = double.IsFinite(m[b]) ? 1 + mt.Values.Count(o => double.IsFinite(o[b]) && o[b] > m[b]) : 0;   // rank(ascending=False, method="min")
        return mt;
    }

    static Month AllRow(List<Reading> d, Dictionary<int, Month> mt)
    {
        var a = new Month();
        double n = d.Count, days = d.Select(r => r.Date).Distinct().Count();
        a["Readings"] = n; a["Days with data"] = days;
        a["Mean value"] = NanMean(d.Select(r => r.V)); a["Min value"] = NanMin(d.Select(r => r.V)); a["Max value"] = NanMax(d.Select(r => r.V));
        a["Extreme readings"] = d.Count(r => r.Ext);
        a["Extreme share"] = a["Extreme readings"] / n;
        foreach (var c in new[] { "Upper extremes", "Lower extremes", "Persistent periods", "Confirmed shift periods", "Abnormal changes", "Material changes", "Events", "Data gap hours", "Sustained deviation (h)" })
            a[c] = mt.Values.Sum(m => m[c]);
        a["Confirmed share"] = a["Confirmed shift periods"] / n;
        a["Material changes per day"] = a["Material changes"] / Math.Max(days, 1);
        a["Mean materiality score"] = NanMean(d.Select(r => r.Score));
        a["Max materiality score"] = NanMax(d.Select(r => r.Score));
        a["Max |Z|"] = NanMax(d.Select(r => Math.Abs(r.Z)));
        return a;
    }

    static Month DnStats(List<Reading> s, double ivl)
    {
        double n = Math.Max(s.Count, 1);
        return new Month
        {
            ["Mean value"] = NanMean(s.Select(r => r.V)), ["Min value"] = NanMin(s.Select(r => r.V)), ["Max value"] = NanMax(s.Select(r => r.V)),
            ["Extreme share"] = s.Count(r => r.Ext) / n, ["Upper extremes"] = s.Count(r => r.Dir == "upper"), ["Lower extremes"] = s.Count(r => r.Dir == "lower"),
            ["Sustained deviation (h)"] = (s.Count(r => r.State == "Persistent") + s.Count(r => r.Conf)) * ivl / 60,
            ["Confirmed share"] = s.Count(r => r.Conf) / n, ["Mean materiality score"] = NanMean(s.Select(r => r.Score)),
            ["Max |Z|"] = NanMax(s.Select(r => Math.Abs(r.Z))),
        };
    }

    static readonly Dictionary<string, string> FMTS = new()
    {
        ["Mean value"] = "0.00", ["Min value"] = "0.00", ["Max value"] = "0.00", ["Extreme share"] = "0.0%", ["Confirmed share"] = "0.0%",
        ["Sustained deviation (h)"] = "0.0", ["Material changes per day"] = "0.0", ["Mean materiality score"] = "0.000",
        ["Max materiality score"] = "0.000", ["Max |Z|"] = "0.00", ["Data gap hours"] = "0.0", ["Days with data"] = "0",
    };

    static string Pct0(double x) => Stats.Fixed(x * 100, 0, false) + "%";
    static string F0(double x) => Stats.Fixed(x, 0, false);
    static string F1(double x) => Stats.Fixed(x, 1, false);

    sealed record Rec(string Improve, string Recommendation, string Why, string Measure, string Learn, bool High);

    static List<Rec> Recommendations(int mk, List<Reading> d, Dictionary<int, Month> mt, int? window, double? kE, double ivl)
    {
        var s = d.Where(r => r.MK == mk).ToList();
        var row = mt[mk];
        var R = new List<Rec>();
        var lo = s.Where(r => r.Dir == "lower").ToList();
        var up = s.Where(r => r.Dir == "upper").ToList();
        double loN = lo.Count > 0 ? lo.Count(r => r.Dn == "Night") / (double)lo.Count : 0;
        double upD = up.Count > 0 ? up.Count(r => r.Dn == "Day") / (double)up.Count : 0;
        string wTxt = window is { } w ? $"{w}-reading" : "short";
        if (row["Confirmed share"] >= 0.15)
            R.Add(new("Operating level", "● Review what changed when the level shifted",
                $"Confirmed shift share: {Pct0(row["Confirmed share"])} of readings ({F0(row["Confirmed shift periods"] * ivl / 60)} h). The value stayed away from its baseline for " +
                "N_M readings in a row with a high mean |Z| - check setpoint or schedule changes, sensor drift or an equipment fault.",
                "Confirmed share", "Confirmed/Materialized Shift", true));
        if (upD >= 0.65 && loN >= 0.5 && up.Count > 0 && lo.Count > 0)
            R.Add(new("Daily cycle", "● Check the day/night pattern before acting on single extremes",
                $"Upper extremes happen mostly by day ({Pct0(upD)}) and lower extremes mostly at night ({Pct0(loN)}). " +
                $"With a {wTxt} baseline the normal daily swing itself is flagged. If the swing is intended (setback), consider Window = 96 (24 h of 15-minute data).",
                "Extreme share", "Window (W)", false));
        else if (row["Extreme share"] >= 0.10)
            R.Add(new("Sensitivity", "● Consider a longer baseline window",
                $"Extreme share is {Pct0(row["Extreme share"])} of readings" + (kE is { } k && k != 0 ? $", well above the ~5% expected at K_E = {Py.FormatG(k)}" : "") +
                ". A longer Window (96 = 24 h) or a higher K_E would flag fewer routine swings.", "Extreme share", "K_E", false));
        if (row["Material changes per day"] >= 3)
            R.Add(new("Stability", "● Check for hunting or short-cycling",
                $"Material changes: {F1(row["Material changes per day"])} per day - fast changes that repeat within the frequency window. " +
                "Check valve/damper control loops and compressor or fan staging.", "Material changes per day", "MaterialChangeFlag", true));
        if (row["Data gap hours"] >= 6)
            R.Add(new("Data quality", "● Fix the data gaps",
                $"Missing data: {F1(row["Data gap hours"])} h in gaps longer than three reading intervals. Events inside a gap cannot be detected.",
                "Data gap hours", "Data gaps", true));
        return R;
    }

    static readonly (string, string, string, string)[] ColumnDescriptor =
    [
        ("Timestamp", "Time of the reading", "—", "Input"), ("Value", "The reading", "—", "Input"),
        ("AbnormalChangeFlag", "Unusually fast change: |ROC_ZScore| ≥ ROC_K", "ROC_K", "Change"),
        ("ConfirmedShiftFlag", "Reading is in a Confirmed/Materialized Shift", "N_M, K_M", "Materiality"),
        ("DeltaLower", "LowerLimit − Value (positive = below the band)", "limits", "Extreme"),
        ("DeltaLower_pct", "DeltaLower as % of LowerLimit", "limits", "Extreme"),
        ("DeltaUpper", "Value − UpperLimit (positive = above the band)", "limits", "Extreme"),
        ("DeltaUpper_pct", "DeltaUpper as % of UpperLimit", "limits", "Extreme"),
        ("DeltaX", "Change from the previous reading", "—", "Change"),
        ("EventEndTime", "End of the event this reading belongs to", "K_P, N_EXIT", "Persistence"),
        ("EventStartTime", "Start of the event this reading belongs to", "K_E", "Persistence"),
        ("ExtremeDirection", "upper / lower / none", "Method, K_E", "Extreme"),
        ("ExtremeFlag", "Reading outside the normal range", "Method, Window, K_E, p, K_IQR", "Extreme"),
        ("FrequencyCount", "Abnormal changes in the last frequency window", "Frequency window", "Change"),
        ("LowerLimit", "Lower edge of the normal range: MA − K_E·σ", "Method, Window, K_E", "Extreme"),
        ("MaterialChangeFlag", "Abnormal change that recurs (FrequencyCount ≥ min)", "Min recurrences", "Change"),
        ("MaterialExtremeFlag", "Extreme that also lasted N_P readings", "N_P", "Materiality"),
        ("MaterialityScore", "0–1 ranking: Wm·magnitude + Wd·duration + Wf·frequency", "Weights, K_E, N_M", "Materiality"),
        ("MeanZ_event", "Average |Z| over the event so far", "—", "Persistence"),
        ("MovingAverage", "Baseline (rolling mean over Window)", "Method, Window, α", "Extreme"),
        ("PersistenceCount", "Readings in the current event", "K_P, N_EXIT", "Persistence"),
        ("ROC", "Rate of change: (x(t) − x(t−h)) / h", "ROC horizon", "Change"),
        ("ROC_MeanBaseline", "Rolling mean of ROC", "ROC baseline window", "Change"),
        ("ROC_StdDev", "Rolling std of ROC", "ROC baseline window", "Change"),
        ("ROC_ZScore", "(ROC − mean) / std", "ROC baseline window", "Change"),
        ("RollingStdDev", "σ used for the limits", "Method, Window", "Extreme"),
        ("State", "Normal, Extreme triggered, Extreme/elevated, Persistent, Confirmed/Materialized Shift, Persistence ends", "K_E, K_P, N_P, N_M, K_M, N_EXIT", "Persistence"),
        ("TimeGap_min", "Minutes since the previous reading in the file (readings after a gap > Max time gap are removed)", "Max time gap (min)", "Data quality"),
        ("UpperLimit", "Upper edge of the normal range: MA + K_E·σ", "Method, Window, K_E", "Extreme"),
        ("ZScore", "(Value − MA) / σ", "Method, Window", "Extreme"),
        ("Day/Night", "Day or night category of the reading", "time of day", "Input"),
    ];

    // ------------------------------------------------------------------ AI review
    /// <summary>_ai_items: one AI content field as (bold title, text) lines.</summary>
    static List<(string Title, string Text)> AiItems(JsonNode? value)
    {
        var outList = new List<(string, string)>();
        switch (value)
        {
            case null: return outList;
            case JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String:
                var str = v.GetValue<string>();
                if (str.Length > 0) outList.Add(("", str));
                return outList;
            case JsonObject o:
                if (o.Count == 0) return outList;
                string title = Truthy(o["title"]) ? S(o["title"]) : Truthy(o["promise"]) ? S(o["promise"]) : "";
                var rest = o.Where(kv => kv.Key != "title" && Truthy(kv.Value) || kv.Key != "title" && kv.Value is JsonValue jv && D(jv) == 0)
                            .Where(kv => kv.Value is not null && !(kv.Value is JsonValue sv && sv.GetValueKind() == System.Text.Json.JsonValueKind.String && sv.GetValue<string>().Length == 0) && !(kv.Value is JsonArray ea && ea.Count == 0))
                            .Select(kv => kv.Key != "text" ? $"{Cap(kv.Key.Replace('_', ' '))}: {PyRepr(kv.Value)}" : S(kv.Value)).ToList();
                if (o["context"] is JsonArray ctx)
                    rest = Truthy(o["hypothesis"]) ? ctx.Select(x => S(x)).Append(S(o["hypothesis"])).ToList() : ctx.Select(x => S(x)).ToList();
                outList.Add((title, string.Join(" ", rest.Where(r => r.Length > 0))));
                return outList;
            case JsonArray a:
                foreach (var x in a) outList.AddRange(AiItems(x));
                return outList;
            default:
                var s2 = S(value);
                if (s2.Length > 0) outList.Add(("", s2));
                return outList;
        }
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
    /// <summary>str() of a value inside an f-string: lists print as Python lists.</summary>
    static string PyRepr(JsonNode? n) => n is JsonArray a ? "[" + string.Join(", ", a.Select(x => x is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? "'" + v.GetValue<string>() + "'" : PyRepr(x))) + "]" : Str(n);

    static readonly (string Key, string Title)[] AiSections =
    [
        ("summary_bullets", "Summary"), ("normal_behavior", "Normal behaviour"), ("abnormality_notes", "Abnormal periods"), ("gap_note", "Data gaps"),
        ("minor_observations", "Minor observations"), ("changes", "Rate of change"), ("volatility", "Volatility"), ("outside_temperature", "Outside temperature"),
        ("flags_explanation", "Why the engine flagged what it did"), ("recommendations_operations", "Recommendations: operations"),
        ("recommendations_analytics", "Recommendations: analytics settings"), ("market_review", "Results against the reference document"),
        ("market_note", ""), ("limitations", "Limitations"),
    ];

    public static string AiSourceLine(ReportText? text)
    {
        if (text is null) return "No AI wording was requested for this report.";
        if (text.Source == "openai")
        {
            var line = $"Wording by OpenAI ({text.Model}); every number was checked against the data.";
            if (text.Removed.Count > 0) line += $" {text.Removed.Count} sentence(s) with unverified numbers were removed.";
            return line;
        }
        return "Plain built-in wording (AI not used)." + (text.Note.Length > 0 ? $" {text.Note}" : "");
    }

    static void WriteAiSheet(XlsxBuilder wb, ReportText? text, string gen)
    {
        var ws = wb.AddSheet("AI review");
        ws.Width("A", 3.6); ws.Width("B", 34); ws.Width("C", 110);
        TitleBar(ws, "AI review", $"Report generated: {gen}", 4);
        Put(ws, "B5", "< Back to summary worksheet", link: LinkTo("Summary"));
        Put(ws, "B6", AiSourceLine(text), F(10, i: true, color: NOTE));
        Put(ws, "B7", "Causes are hypotheses to check, not conclusions. The figures on the other tabs are computed by the app.", F(9, i: true, color: NOTE));
        int r = 9;
        var content = text?.Content ?? [];
        foreach (var (key, title) in AiSections)
        {
            var items = AiItems(content[key]);
            if (items.Count == 0) continue;
            if (title.Length > 0)
            {
                Band(ws, r, 2, 3, GRAY);
                Put(ws, $"B{r}", title, F(11, true), GRAY);
                r++;
            }
            foreach (var (t, body) in items)
            {
                if (t.Length > 0) Put(ws, $"B{r}", t, F(10, true), al: Al.Wrap);
                bool plain = t.Length > 0 || key is "normal_behavior" or "flags_explanation" or "gap_note" or "market_note";
                Put(ws, $"C{r}", (plain ? "" : "● ") + body, F(10), al: Al.Wrap);
                ws.Height(r, Math.Max(15, 15 * (1 + body.Length / 120)));
                r++;
            }
            r++;
        }
        ws.ShowGridLines = false;
    }

    // ------------------------------------------------------------------ charts (report_xlsx_charts.py, as native charts)
    static ChartSpec MonthBars(List<Month> ms, string col, string title, bool pct, string fmt)
    {
        var v = ms.Select(m => (double?)(double.IsFinite(m[col]) ? m[col] : double.NaN)).ToList();
        int worst = -1;
        for (int i = 0; i < v.Count; i++) if (v[i] is { } x && double.IsFinite(x) && (worst < 0 || x > v[worst]!.Value)) worst = i;
        return new ChartSpec
        {
            Kind = ChartKind.Column, Title = title, Categories = ms.Select(m => m.Label).ToList(), Legend = false, DataLabels = ms.Count <= 8,
            DataLabelFormat = fmt, ValueFormat = pct ? "0%" : "General", WidthIn = 6, HeightIn = 2.9,
            Series = [new ChartSeries { Name = title, Values = v, Color = BLUE, PointColors = v.Select((_, i) => i == worst ? ORANGE : BLUE).ToList() }],
        };
    }

    // ------------------------------------------------------------------ the workbook
    public static XlsxBuilder Build(ResultsFile rf, JsonObject? facts, ReportText? text, string location, string units, string sourceName = "", bool includeData = true, DateTime? now = null)
    {
        var d = Normalize(rf);
        if (d.Count < 2) throw new InvalidOperationException("Need at least 2 readings to build the Excel report.");
        string site = location.Length > 0 ? location : "Sensor", unit = units ?? "";
        string gen = (now ?? DateTime.Now).ToString("MM/dd/yyyy HH:mm", Inv);
        var steps = Enumerable.Range(1, d.Count - 1).Select(i => (d[i].T - d[i - 1].T).TotalMinutes).ToList();
        double ivl = steps.Count > 0 ? Py.Median(steps) : 0;
        if (ivl == 0 || double.IsNaN(ivl)) ivl = 15.0;
        var sIn = O(facts, "settings_in_file");
        int? window = D(sIn["window"]) is { } wv && wv != 0 ? (int)wv : null;
        double? kE = D(sIn["k_e"]);
        var ev = FindEvents(d, ivl);
        var gaps = FindGaps(d, ivl);
        var mt = MonthlyTable(d, ev, gaps, ivl);
        var allr = AllRow(d, mt);
        var months = mt.Keys.ToList();
        var mname = months.ToDictionary(m => m, m => mt[m].Label);
        var mlong = months.ToDictionary(m => m, m => new DateTime(m / 100, m % 100, 1).ToString("MMMM yyyy", Inv));
        var recs = months.ToDictionary(m => m, m => Recommendations(m, d, mt, window, kE, ivl));
        string settingsTxt = (window is { } ww ? $"Window {ww}" : "Window not detected") + (kE is { } ke && ke != 0 ? $", K_E {Py.FormatG(ke)}" : "");
        var wb = new XlsxBuilder();

        // ---------------- Summary
        var ws = wb.AddSheet("Summary");
        foreach (var (col, w) in "ABCDEFG".Zip(new[] { 3.6, 27.6, 50.9, 74.75, 11.75, 26.25, 4 })) ws.Width(col.ToString(), w);
        TitleBar(ws, "Results analysis summary: Monthly overview", $"Report generated: {gen}", 6);
        Put(ws, "B6", "Hello,", F(11));
        DateTime tmin = d.Min(r => r.T), tmax = d.Max(r => r.T);
        Put(ws, "B7", $"Below is a summary of the {months.Count} month{(months.Count != 1 ? "s" : "")} of readings for {site} " +
                      $"({d.Count.ToString("N0", Inv)} readings, {tmin.ToString("MM/dd/yyyy", Inv)} – {tmax.ToString("MM/dd/yyyy", Inv)}), and our recommendations.", F(11));
        Put(ws, "B8", "Use the tabs at the bottom to find more detail about each month, including event-level actions.", F(11));
        Put(ws, "B9", "Read the Guide", link: LinkTo("Guide"));
        Put(ws, "C9", "See the charts (go to 'Dashboard')", link: LinkTo("Dashboard"));
        Put(ws, "D9", "Read the AI review (go to 'AI review')", link: LinkTo("AI review"));
        int r = 11;
        var bullets = AiItems((text?.Content ?? [])["summary_bullets"]).Select(x => x.Text).Take(4).ToList();
        if (bullets.Count > 0)
        {
            Band(ws, r, 1, 6, GRAY);
            ws.Merge($"B{r}:C{r}");
            Put(ws, $"B{r}", "AI summary", F(11, true), GRAY, Al.Mid);
            Put(ws, $"D{r}", AiSourceLine(text), F(9, i: true, color: NOTE), GRAY, Al.Mid);
            ws.Height(r, 22);
            r++;
            foreach (var b in bullets)
            {
                ws.Merge($"B{r}:F{r}");
                Put(ws, $"B{r}", "● " + b, F(10), al: Al.Wrap);
                ws.Height(r, Math.Max(16, 15 * (1 + b.Length / 150)));
                r++;
            }
            r += 2;
        }
        foreach (var m in months)
        {
            Band(ws, r, 1, 6, GRAY);
            ws.Merge($"B{r}:C{r}");
            Put(ws, $"B{r}", $"{mlong[m]}  /  Sensor: {site}" + (unit.Length > 0 ? $" ({unit})" : ""), F(11), GRAY, Al.Mid);
            Put(ws, $"D{r}", $"Rank by mean materiality: {(int)mt[m]["Rank: mean materiality"]} out of {months.Count} months  ·  extremes {Pct0(mt[m]["Extreme share"])} of readings", F(10), GRAY, Al.Mid);
            Put(ws, $"E{r}", "Status:", F(10), GRAY, Al.Mid);
            var rl = recs[m];
            Put(ws, $"F{r}", rl.Count > 0 ? $"{rl.Count} recommendation{(rl.Count != 1 ? "s" : "")}" : "No recommendations for now", F(10), rl.Count > 0 ? YEL : GRAY, Al.Mid);
            ws.Height(r, 22);
            r += 2;
            if (rl.Count > 0)
            {
                foreach (var (c, t) in "BCDF".Zip(new[] { "Improve", "Recommendations", "Why have we recommended this?", "Learn more" }))
                    Put(ws, $"{c}{r}", t, F(10), bd: Bd.Bot);
                Put(ws, $"E{r}", null, F(10), bd: Bd.Bot);
                r++;
                foreach (var x in rl)
                {
                    Put(ws, $"B{r}", "        " + x.Improve, F(10), al: Al.Wrap);
                    Put(ws, $"C{r}", x.Recommendation, F(10, true), al: Al.Wrap);
                    Put(ws, $"D{r}", x.Why, F(10), al: Al.Wrap);
                    ws.Height(r, 42);
                    Put(ws, $"F{r}", x.Learn, al: Al.Wrap, link: x.Learn == "Data gaps" ? LinkTo("Data gaps") : LinkTo("Column descriptor"));
                    r++;
                }
                r++;
                Put(ws, $"C{r}", $"Show events and benchmarks for this month (go to '{mname[m]}')", link: LinkTo(mname[m]));
                r += 3;
            }
            else
            {
                Put(ws, $"B{r}", "This month is performing well, no opportunities found", F(10));
                r++;
                Put(ws, $"B{r}", $"Show all the benchmarks (go to '{mname[m]}')", link: LinkTo(mname[m]));
                r += 3;
            }
        }
        double gh = gaps.Sum(g => g.Hours);
        Band(ws, r, 1, 6, GRAY);
        ws.Merge($"B{r}:C{r}");
        Put(ws, $"B{r}", "Data quality  /  Gaps in the readings", F(11), GRAY, Al.Mid);
        Put(ws, $"D{r}", $"{gaps.Count} gaps, {F1(gh)} hours of missing data", F(10), GRAY, Al.Mid);
        Put(ws, $"E{r}", "Status:", F(10), GRAY, Al.Mid);
        Put(ws, $"F{r}", gh >= 6 ? "Gaps to review" : "OK", F(10), gh >= 6 ? YEL : GRAY, Al.Mid);
        Put(ws, $"B{r + 2}", "Show the gaps (go to 'Data gaps')", link: LinkTo("Data gaps"));
        ws.ShowGridLines = false;

        // ---------------- AI review
        WriteAiSheet(wb, text, gen);

        // ---------------- Dashboard
        var wdb = wb.AddSheet("Dashboard");
        wdb.Width("A", 3.6);
        for (int c = 2; c <= 21; c++) wdb.Width(c, 11);
        TitleBar(wdb, "Dashboard", $"Report generated: {gen}", 20);
        Put(wdb, "B5", "< Back to summary worksheet", link: LinkTo("Summary"));
        Put(wdb, "B6", "Charts for the whole period. The monthly figures behind them are in the table below.", F(10, i: true, color: NOTE));
        const int T0 = 9;
        Put(wdb, $"B{T0 - 1}", "Monthly figures", F(11, true));
        string[] th = ["Month", "Extreme share", "Confirmed share", "Sustained deviation (h)", "Material changes per day", "Investigate",
                       "Review", "Monitor", "Upper – Day", "Upper – Night", "Lower – Day", "Lower – Night"];
        HeaderRow(wdb, T0, 2, th, dark: false);
        wdb.Height(T0, 28);
        for (int k = 0; k < months.Count; k++)
            for (int i = 0; i < th.Length; i++)
            {
                object? v = th[i] == "Month" ? mt[months[k]].Label : mt[months[k]][th[i]];
                Put(wdb, T0 + 1 + k, 2 + i, v, F(), fmt: FMTS.GetValueOrDefault(th[i], "0"), bd: Bd.Box);
            }
        r = T0 + months.Count + 3;
        var ms = months.Select(m => mt[m]).ToList();
        Put(wdb, $"B{r}", "By month", F(11, true));
        wdb.Chart(MonthBars(ms, "Extreme share", "Extreme readings, share of readings", true, "0%"), r + 1, 2, 560, 270);
        wdb.Chart(MonthBars(ms, "Confirmed share", "Confirmed/Materialized Shift, share of readings", true, "0%"), r + 1, 11, 560, 270);
        wdb.Chart(MonthBars(ms, "Sustained deviation (h)", "Sustained deviation (Persistent + Confirmed), hours", false, "0"), r + 16, 2, 560, 270);
        wdb.Chart(MonthBars(ms, "Material changes per day", "Material changes per day", false, "0.0"), r + 16, 11, 560, 270);
        r += 31;
        Put(wdb, $"B{r}", "Orange bar = highest month for that measure.", F(9, i: true, color: NOTE));
        r += 2;
        Put(wdb, $"B{r}", "Events and extremes", F(11, true));
        var labs = ms.Select(m => m.Label).ToList();
        wdb.Chart(new ChartSpec
        {
            Kind = ChartKind.Column, Stacked = true, Title = "Events by action", Categories = labs, WidthIn = 6, HeightIn = 2.8,
            Series = [new ChartSeries { Name = "Investigate", Values = ms.Select(m => (double?)m["Investigate"]).ToList(), Color = ORANGE },
                      new ChartSeries { Name = "Review", Values = ms.Select(m => (double?)m["Review"]).ToList(), Color = BLUE },
                      new ChartSeries { Name = "Monitor", Values = ms.Select(m => (double?)m["Monitor"]).ToList(), Color = AQUA }],
        }, r + 1, 2, 560, 270);
        wdb.Chart(new ChartSpec
        {
            Kind = ChartKind.Column, Title = "Extreme readings by direction and time of day", Categories = labs, WidthIn = 6, HeightIn = 2.8,
            Series = [new ChartSeries { Name = "Upper – Day", Values = ms.Select(m => (double?)m["Upper – Day"]).ToList(), Color = ORANGE },
                      new ChartSeries { Name = "Upper – Night", Values = ms.Select(m => (double?)m["Upper – Night"]).ToList(), Color = "F5B49A" },
                      new ChartSeries { Name = "Lower – Day", Values = ms.Select(m => (double?)m["Lower – Day"]).ToList(), Color = BLUE },
                      new ChartSeries { Name = "Lower – Night", Values = ms.Select(m => (double?)m["Lower – Night"]).ToList(), Color = "9EC5F4" }],
        }, r + 1, 11, 560, 270);
        r += 16;
        Put(wdb, $"B{r}", "Lighter bars = night. Investigate = Confirmed shift, Review = Persistent, Monitor = shorter events.", F(9, i: true, color: NOTE));
        r += 2;
        // time of day: share of readings flagged Extreme by hour and month, as coloured cells
        Put(wdb, $"B{r}", "Time of day", F(11, true));
        r++;
        Put(wdb, $"B{r}", "Share of readings flagged Extreme, by hour of day and month (darker = more)", F(10, true));
        r++;
        for (int h = 0; h < 24; h++) Put(wdb, r, 3 + h, h.ToString("00", Inv), F(8, true), al: Al.Mid);
        r++;
        double vmax = 0.3;
        var heat = new Dictionary<(int, int), double>();
        foreach (var g in d.GroupBy(x => (x.MK, x.T.Hour))) heat[g.Key] = g.Count(x => x.Ext) / (double)g.Count();
        if (heat.Count > 0) vmax = Math.Max(0.3, heat.Values.Max());
        foreach (var m in months)
        {
            Put(wdb, r, 2, mt[m].Label, F(9), al: Al.Mid);
            for (int h = 0; h < 24; h++)
            {
                if (!heat.TryGetValue((m, h), out var share)) continue;
                int idx = Math.Min(SEQ.Length - 1, (int)(share / vmax * SEQ.Length));
                Put(wdb, r, 3 + h, share, F(7, color: idx >= 4 ? "FFFFFF" : "000000"), SEQ[idx], fmt: "0%");
            }
            r++;
        }
        for (int c = 3; c <= 26; c++) wdb.Width(c, Math.Max(c <= 21 ? 11 : 5.5, 5.5));
        r++;
        var hours = Enumerable.Range(0, 24).Select(h => h.ToString("00", Inv)).ToList();
        wdb.Chart(new ChartSpec
        {
            Kind = ChartKind.Column, Title = "Upper and lower extremes by hour of day (whole period)", Categories = hours, WidthIn = 12, HeightIn = 2.6,
            Series = [new ChartSeries { Name = "Upper extremes", Values = Enumerable.Range(0, 24).Select(h => (double?)d.Count(x => x.Dir == "upper" && x.T.Hour == h)).ToList(), Color = ORANGE },
                      new ChartSeries { Name = "Lower extremes", Values = Enumerable.Range(0, 24).Select(h => (double?)d.Count(x => x.Dir == "lower" && x.T.Hour == h)).ToList(), Color = BLUE }],
        }, r, 2, 1150, 250);
        r += 15;
        // by day
        Put(wdb, $"B{r}", "By day", F(11, true));
        var days = d.GroupBy(x => x.Date).OrderBy(g => g.Key).ToList();
        var dlabs = days.Select(g => g.Key.ToString("yyyy-MM-dd", Inv)).ToList();
        var daily = new ChartSpec
        {
            Kind = ChartKind.Line, Title = $"Daily value ({unit})", Categories = dlabs, WidthIn = 12, HeightIn = 3, LegendPosition = "t",
            Series = [new ChartSeries { Name = "Daily mean", Values = days.Select(g => (double?)NanMean(g.Select(x => x.V))).ToList(), Color = BLUE, LineWidthPt = 1.6 },
                      new ChartSeries { Name = "Daily min", Values = days.Select(g => (double?)NanMin(g.Select(x => x.V))).ToList(), Color = "B8C4D2", LineWidthPt = 0.8 },
                      new ChartSeries { Name = "Daily max", Values = days.Select(g => (double?)NanMax(g.Select(x => x.V))).ToList(), Color = "B8C4D2", LineWidthPt = 0.8 }],
        };
        if (rf.ReferenceColumn is { } refName && AiReportDocx.SameUnits(refName, unit))
        {
            var groups = rf.Series.Count > 0 ? rf.Series : [("", Enumerable.Range(0, rf.Rows.Length).ToArray())];
            for (int k = 0; k < groups.Count; k++)
            {
                var byDay = groups[k].Item2.GroupBy(i => rf.Times[i].Date).ToDictionary(g => g.Key, g => NanMean(g.Select(i => rf.Num(refName, i))));
                daily.Series.Add(new ChartSeries
                {
                    Name = $"{refName} (daily mean)" + (groups.Count > 1 && groups[k].Item1.Length > 0 ? $" - {groups[k].Item1.Split(" · ")[0]}" : ""),
                    Values = days.Select(g => byDay.TryGetValue(g.Key, out var o) && double.IsFinite(o) ? (double?)o : null).ToList(),
                    Color = ReportCharts.ReferenceColor, LineWidthPt = 1.6, Dashed = k % 2 == 1,
                });
            }
        }
        wdb.Chart(daily with { YRange = ReportCharts.NiceRange(daily.Series.SelectMany(x => x.Values)) }, r + 1, 2, 1150, 300);
        r += 17;
        wdb.Chart(new ChartSpec
        {
            Kind = ChartKind.Column, Stacked = true, Title = "Hours in Persistent and Confirmed-shift states per day", Categories = dlabs, WidthIn = 12, HeightIn = 2.4,
            ValueAxisTitle = "hours",
            Series = [new ChartSeries { Name = "Persistent", Values = days.Select(g => (double?)(g.Count(x => x.State == "Persistent") * ivl / 60)).ToList(), Color = BLUE },
                      new ChartSeries { Name = "Confirmed shift", Values = days.Select(g => (double?)(g.Count(x => x.Conf) * ivl / 60)).ToList(), Color = ORANGE }],
        }, r, 2, 1150, 240);
        r += 13;
        wdb.Chart(new ChartSpec
        {
            Kind = ChartKind.Column, Title = "Share of readings flagged Extreme per day", Categories = dlabs, WidthIn = 12, HeightIn = 2.4, ValueFormat = "0%", Legend = false,
            Series = [new ChartSeries { Name = "Extreme share", Values = days.Select(g => (double?)(g.Count(x => x.Ext) / (double)g.Count())).ToList(), Color = BLUE }],
        }, r, 2, 1150, 240);
        wdb.ShowGridLines = false;

        // ---------------- Trends
        var tr = O(facts, "trends");
        if (Truthy(tr["available"]))
        {
            var wt = wb.AddSheet("Trends");
            bool dly = Truthy(tr["daily_data"]);
            string[] cols = dly ? ["month", "average", "stuck_hours", "missing_hours", "extreme_pct", "same_time_flag_pct"]
                                : ["month", "average", "daytime", "night", "daily_swing", "swings_per_day", "large_jumps_per_day", "stuck_hours", "missing_hours", "extreme_pct", "same_time_flag_pct"];
            var heads = new Dictionary<string, string>
            {
                ["month"] = "Month", ["average"] = "Average", ["daytime"] = "Daytime (12-18)", ["night"] = "Night (23-07)", ["daily_swing"] = "Daily swing",
                ["swings_per_day"] = "Up/down swings per day", ["large_jumps_per_day"] = "Large jumps per day", ["stuck_hours"] = "Stuck hours",
                ["missing_hours"] = "Missing hours", ["extreme_pct"] = "Extreme %", ["same_time_flag_pct"] = "Stands out vs same time (%)",
            };
            foreach (var (col, w) in "ABCDEFGHIJKLM".Zip(new[] { 3.6, 12 }.Concat(Enumerable.Repeat(14.0, 11)))) wt.Width(col.ToString(), w);
            TitleBar(wt, "Trends, forecast and early warnings", $"Report generated: {gen}", cols.Length + 1);
            Put(wt, "B5", "< Back to summary worksheet", link: LinkTo("Summary"));
            r = 7;
            Put(wt, $"B{r}", "Signals", F(11, true)); r++;
            var sig = Objs(tr, "signals").ToList();
            if (sig.Count == 0) { Put(wt, $"B{r}", "No trend changes, stuck or missing data or early warnings were found.", F()); r++; }
            foreach (var x in sig)
            {
                Put(wt, $"B{r}", S(x["priority"]), F(10, true)); Put(wt, $"C{r}", S(x["title"]), F(10, true)); Put(wt, $"D{r}", S(x["text"]), F());
                r++;
            }
            r++;
            Put(wt, $"B{r}", "Monthly figures", F(11, true)); r++;
            HeaderRow(wt, r, 2, cols.Select(c => heads[c]).ToList(), dark: false);
            wt.Height(r, 30);
            foreach (var row in Objs(tr, "monthly"))
            {
                r++;
                for (int i = 0; i < cols.Length; i++) Put(wt, r, 2 + i, CellValue(row[cols[i]]), F(), bd: Bd.Box);
            }
            r += 2;
            var fc = O(tr, "forecast");
            if (Truthy(fc["available"]))
            {
                Put(wt, $"B{r}", "Next-day expected range", F(11, true)); r++;
                Put(wt, $"B{r}", Forecasting.Describe(fc, units) + $" Early warnings in the last 7 days: {Str(fc["warning_runs"])}.", F(10, i: true, color: NOTE));
                r++;
                HeaderRow(wt, r, 2, ["Time", "Expected", "Low", "High"], dark: false);
                foreach (var n in Objs(fc, "next"))
                {
                    r++;
                    string[] keys = ["time", "expected", "low", "high"];
                    for (int i = 0; i < 4; i++) Put(wt, r, 2 + i, CellValue(n[keys[i]]), F(), bd: Bd.Box);
                }
            }
            wt.ShowGridLines = false;
        }

        // ---------------- Guide
        var wg = wb.AddSheet("Guide");
        TitleBar(wg, "Guide", "", 12);
        wg.Width("A", 3.6); wg.Width("B", 28); wg.Width("C", 4); wg.Width("D", 100);
        Put(wg, "B6", $"This report summarises the Extreme & Change analysis of {site} and gives recommendations and benchmarks for each month.");
        Put(wg, "B7", "It shows when the readings left their normal range, how long deviations lasted, how often the value changed abnormally fast, and how much data is missing.");
        Put(wg, "B9", "How to use this report", F(11, true));
        Put(wg, "B10", "Use the tabs at the bottom of the screen to move through the workbook.");
        Put(wg, "B12", "Tab (at the bottom of the screen)", F(10, true), LAB);
        Fill(wg, "C12", LAB);
        Put(wg, "D12", "What is on the tab?", F(10, true), LAB);
        var tabs = new (string, string[])[]
        {
            ("Summary", ["Overview of each month with recommendations, the AI summary, and links to the month tabs."]),
            ("AI review", ["The written analysis: summary, normal behaviour, abnormal periods, changes, recommendations and limitations."]),
            ("Dashboard", ["Charts: monthly measures, events and extremes, time-of-day heatmap and the daily overview."]),
            ("Month tabs", ["● Analysis funnel: extreme share, sustained deviation hours and material changes per day, with the month's rank.",
                            "● Recommendations with this month vs the best and worst month, and more benchmarks (also day vs night).",
                            "● A chart of the readings against the normal range, and every event sorted by materiality."]),
            ("Data gaps", ["Every break in the data longer than three reading intervals, with the hours missing."]),
            ("Events", ["All events in the whole period in one filterable list."]),
            ("Daily overview", ["One row per day: readings, value range, extremes, persistent and confirmed periods, changes."]),
            ("Monthly metrics", ["The monthly figures behind the Summary and month tabs."]),
            ("Column descriptor", ["What every column of the results file means and which parameters drive it."]),
            ("Data", [includeData ? "The results file as exported by the app." : "Not included in this report (option off)."]),
        };
        r = 13;
        foreach (var (t, lines) in tabs)
        {
            string target = t == "Month tabs" ? mname[months[0]] : t;
            Put(wg, $"B{r}", t, F(10, true, LINK, true), link: LinkTo(target));
            foreach (var ln in lines) { Put(wg, $"D{r}", ln, F(10), al: Al.Wrap); r++; }
            r++;
        }
        Put(wg, $"B{r}", "How are the results calculated?", F(11, true));
        r++;
        foreach (var ln in new[]
        {
            $"Each reading is compared with a rolling baseline of the previous readings ({settingsTxt}). |Z| ≥ K_E flags an Extreme reading.",
            "An event continues while |Z| ≥ K_P; after N_P readings it is Persistent, after N_M readings with mean |Z| ≥ K_M it is a Confirmed/Materialized Shift.",
            "The rate of change has its own baseline; |Z_ROC| ≥ ROC_K is an Abnormal Change, and repeats within the frequency window make a Material Change.",
            "The Materiality score (0–1) combines size (|Z|), duration and recurrence. Rank 1 = the month with the most issues.",
            "Recommendations are rules applied to these figures; they point to what to check, they are not a diagnosis of the equipment.",
        }) { Put(wg, $"B{r}", ln); r++; }
        r++;
        Put(wg, $"B{r}", "Learn more: info_main\\Statistical_calc_parameters\\Statistical calc parameters manual.docx", F(9, i: true, color: NOTE));
        wg.ShowGridLines = false;

        // ---------------- Data gaps
        var wgp = wb.AddSheet("Data gaps");
        TitleBar(wgp, "Data gaps", $"Report generated: {gen}", 11);
        string[] gapIntro = [$"The analysis expects one reading about every {Py.RoundInt(ivl)} minutes.",
                             "A gap is any break of more than three reading intervals. No readings, and so no extremes or events, exist inside a gap.",
                             "This tab lists every gap and the time it covers, so missing data is not mistaken for normal operation."];
        for (int i = 0; i < gapIntro.Length; i++) Put(wgp, $"B{6 + i}", gapIntro[i]);
        Put(wgp, "B10", "Summary of gaps", F(11, true));
        Put(wgp, "B11", "Number of gaps");
        Put(wgp, "D11", gaps.Count, F(10, true));
        Put(wgp, "B12", "Missing time (hours)");
        Put(wgp, "D12", gh, F(10, true), fmt: "0.0");
        HeaderRow(wgp, 14, 2, ["From (last reading)", "To (next reading)", "Hours missing", "Readings missing (approx.)", "Day/Night at start", "Severity", "Action"], dark: false, width: 20);
        wgp.Width("A", 3.6); wgp.Width("H", 40);
        for (int k = 0; k < gaps.Count; k++)
        {
            var g = gaps[k];
            int row = 15 + k;
            string sev = g.Hours >= 24 ? "High" : g.Hours >= 6 ? "Medium" : "Low";
            object?[] vals = [g.Frm, g.To, g.Hours, Math.Max((int)Py.RoundInt(g.Hours * 60 / ivl) - 1, 0), g.Dn, sev, sev != "Low" ? "Check the logger / network for this period" : "Monitor"];
            for (int i = 0; i < vals.Length; i++)
                Put(wgp, row, 2 + i, vals[i], F(), fmt: i < 2 ? "yyyy-mm-dd hh:mm" : i == 2 ? "0.0" : null, bd: Bd.Box);
            if (sev != "Low") Fill(wgp, $"G{row}", sev == "High" ? "F4CCCC" : REC);
        }
        if (gaps.Count == 0) Put(wgp, "B15", "No gaps found - the readings are continuous.", F(10));
        wgp.ShowGridLines = false;

        // ---------------- Month tabs
        string[] BH = ["Mean value", "Min value", "Max value", "Extreme share", "Upper extremes", "Lower extremes", "Sustained deviation (h)",
                       "Confirmed share", "Material changes per day", "Mean materiality score", "Max |Z|", "Data gap hours"];
        var funnel = new (string T, string Lab, string Met, string Rk, string Fm)[]
        {
            ("Extreme readings", "Share of readings", "Extreme share", "Rank: extreme share", "0.0%"),
            ("Sustained deviations", "Hours (Persistent + Confirmed)", "Sustained deviation (h)", "Rank: sustained (h)", "0.0"),
            ("Material changes", "Per day", "Material changes per day", "Rank: material changes/day", "0.0"),
        };
        foreach (var m in months)
        {
            var wm = wb.AddSheet(mname[m]);
            foreach (var (col, w) in "ABCDEFGHIJKLMNO".Zip(new[] { 3.6, 18, 3, 22, 3, 20, 3, 40, 13, 13, 13, 13, 13, 13, 13 })) wm.Width(col.ToString(), w);
            for (int rr = 1; rr <= 3; rr++) Band(wm, rr, 2, 15, NAVY);
            var row = mt[m];
            Put(wm, "B2", "We compared each reading with its own rolling baseline using the settings below", F(12, false, "FFFFFF"), NAVY, Al.Mid);
            Put(wm, "K2", $"Rank by mean materiality: {(int)row["Rank: mean materiality"]} of {months.Count} months (1 = most issues)", F(10, false, "FFFFFF"), NAVY, Al.Mid);
            Put(wm, "B3", $"Sensor: {site}" + (unit.Length > 0 ? $" ({unit})" : "") + $",  Period: {mlong[m]},  Value range: {F1(row["Min value"])} – {F1(row["Max value"])} {unit}", F(10, false, "FFFFFF"), NAVY, Al.Mid);
            Put(wm, "K3", $"Report generated: {gen}", F(10, false, "FFFFFF"), NAVY, Al.Mid);
            Band(wm, 4, 2, 15, ACC);
            wm.Height(4, 4);
            Put(wm, "B5", "< Back to summary worksheet", link: LinkTo("Summary"));
            Put(wm, "B6", "Analysis funnel", F(11, true));
            Band(wm, 7, 2, 6, LAB);
            Put(wm, "B7", $"Readings in this month: {((long)row["Readings"]).ToString("N0", Inv)}", F(10), LAB);
            Put(wm, "F7", $"vs other months ({months.Count})", F(10), LAB);
            Band(wm, 7, 8, 15, GRAY);
            Put(wm, "H7", "Recommendations to improve", F(10), GRAY);
            Put(wm, "L7", "Why have we recommended this?", F(10), GRAY);
            for (int k = 0; k < funnel.Length; k++)
            {
                var (t, lab, met, rk, fm) = funnel[k];
                int rr = 9 + 4 * k;
                foreach (var c in "DEF") { Fill(wm, $"{c}{rr}", FH); Fill(wm, $"{c}{rr + 1}", FB); Fill(wm, $"{c}{rr + 2}", FB); }
                Put(wm, $"D{rr}", "   " + t, F(10, true), FH);
                Put(wm, $"D{rr + 1}", lab, F(9), FB, Al.Wrap);
                Put(wm, $"F{rr + 1}", "Rank vs other months", F(9), FB, Al.Wrap);
                Put(wm, $"D{rr + 2}", row[met], F(14, true), FB, fmt: fm);
                Put(wm, $"F{rr + 2}", (int)row[rk], F(14, true), FB);
                wm.Height(rr + 1, 26);
                wm.Height(rr + 2, 24);
            }
            Put(wm, "I9", "This month", F(9)); Put(wm, "J9", "Best month", F(9)); Put(wm, "K9", "Worst month", F(9));
            if (recs[m].Count == 0) Put(wm, "H10", "This month meets the benchmarks - no recommendations", F(10), REC);
            for (int k = 0; k < recs[m].Count; k++)
            {
                var x = recs[m][k];
                int rr = 10 + 3 * k;
                wm.Merge($"H{rr}:H{rr + 1}");
                Put(wm, $"H{rr}", x.Recommendation, F(10, true), REC, Al.Wrap);
                Fill(wm, $"H{rr + 1}", REC);
                string fm = FMTS.GetValueOrDefault(x.Measure, "0.0");
                Put(wm, $"I{rr}", row[x.Measure], F(10, true, x.High ? "FF0000" : "000000"), fmt: fm);
                Put(wm, $"J{rr}", NanMin(ms.Select(o => o[x.Measure])), F(10), fmt: fm);
                Put(wm, $"K{rr}", NanMax(ms.Select(o => o[x.Measure])), F(10), fmt: fm);
                wm.Merge($"L{rr}:O{rr + 1}");
                Put(wm, $"L{rr}", x.Why, F(9), al: Al.Wrap);
            }
            Put(wm, "B23", "More benchmarks", F(11, true));
            foreach (var (col, h) in "HIJKLMN".Zip(new[] { "Measure", "This month", "Best month", "Worst month", "Whole period", "This month – Day", "This month – Night" }))
                Put(wm, $"{col}24", h, F(9, true), "FFFFFF", Al.Wrap, bd: Bd.Bot);
            wm.Height(24, 26);
            var sm = d.Where(x => x.MK == m).ToList();
            var dn = new[] { "Day", "Night" }.ToDictionary(x => x, x => DnStats(sm.Where(y => y.Dn == x).ToList(), ivl));
            for (int k = 0; k < BH.Length; k++)
            {
                string h = BH[k], fm = FMTS.GetValueOrDefault(h, "0");
                int rr = 25 + k;
                Put(wm, $"H{rr}", h, F(10), bd: Bd.Bot);
                Put(wm, $"I{rr}", row[h], F(10, true), fmt: fm, bd: Bd.Bot);
                Put(wm, $"J{rr}", NanMin(ms.Select(o => o[h])), F(10), fmt: fm, bd: Bd.Bot);
                Put(wm, $"K{rr}", NanMax(ms.Select(o => o[h])), F(10), fmt: fm, bd: Bd.Bot);
                Put(wm, $"L{rr}", allr.TryGetValue(h, out var av) ? av : null, F(10), fmt: fm, bd: Bd.Bot);
                Put(wm, $"M{rr}", dn["Day"].TryGetValue(h, out var dv) ? dv : "Not relevant", F(10), fmt: fm, bd: Bd.Bot);
                Put(wm, $"N{rr}", dn["Night"].TryGetValue(h, out var nv) ? nv : "Not relevant", F(10), fmt: fm, bd: Bd.Bot);
            }
            var notesM = new List<string>
            {
                "* Best = lowest month, Worst = highest month for each measure (for Mean/Min/Max value: simply the lowest and highest month).",
                $"* Settings detected in the results: {settingsTxt}.",
            };
            if (window is { } wn)
                notesM.Insert(1, $"* With a {wn}-reading rolling window |Z| cannot exceed (W−1)/√W = {((wn - 1) / Math.Sqrt(wn)).ToString("F2", Inv)}, " +
                                 "so Max |Z| is similar in every month; use Extreme share and the events instead.");
            for (int k = 0; k < notesM.Count; k++) Put(wm, $"H{38 + k}", notesM[k], F(9, i: true, color: NOTE));
            Put(wm, "B42", "Readings against the normal range", F(11, true));
            Put(wm, "B43", "Dashed lines = normal range (moving average ± K_E·σ). Dots outside it are Extreme readings: orange = upper, blue = lower.", F(9, i: true, color: NOTE));
            wm.Chart(MonthDetail(sm, rf, $"{mlong[m]}: readings and normal range" + (unit.Length > 0 ? $" ({unit})" : ""), unit), 44, 2, 1150, 360);
            const int E0 = 68;
            Put(wm, $"B{E0}", "Events in this month", F(11, true));
            Put(wm, $"B{E0 + 1}", "View all events", link: LinkTo("Events", $"B{DATA_HDR}"));
            Put(wm, $"B{E0 + 2}", "* Sorted by materiality score (highest first). Action: Investigate = Confirmed shift, Review = Persistent, " +
                                  "Monitor = shorter events." + (includeData ? " Click the Action to see the readings." : ""), F(9, i: true, color: NOTE));
            foreach (var (col, h) in new[] { ("B", "Start"), ("D", "End"), ("F", "Duration (h)"), ("H", "Highest state"), ("I", "Direction"), ("J", "Peak value"),
                                             ("K", "Max |Z|"), ("L", "Mean |Z|"), ("M", "Max materiality"), ("N", "Day/Night"), ("O", "Action") })
                Put(wm, $"{col}{E0 + 4}", h, F(10, true), "FFFFFF", Al.Wrap, bd: Bd.Bot);
            var em = ev.Where(e => e.MK == m).OrderByDescending(e => e.Score).ToList();   // pandas sort_values is stable here (quicksort on one key may differ for ties)
            for (int k = 0; k < em.Count; k++)
            {
                var e = em[k];
                int rr = E0 + 5 + k;
                Put(wm, $"B{rr}", e.Start, fmt: "yyyy-mm-dd hh:mm");
                Put(wm, $"D{rr}", e.End, fmt: "yyyy-mm-dd hh:mm");
                Put(wm, $"F{rr}", e.Hours, fmt: "0.0");
                Put(wm, $"H{rr}", e.State);
                Put(wm, $"I{rr}", e.Dir);
                Put(wm, $"J{rr}", e.Peak, fmt: "0.00");
                Put(wm, $"K{rr}", e.MaxZ, fmt: "0.00");
                Put(wm, $"L{rr}", e.MeanZ, fmt: "0.00");
                Put(wm, $"M{rr}", e.Score, fmt: "0.000");
                Put(wm, $"N{rr}", e.Dn);
                string a = ActionFor(e.State);
                Put(wm, $"O{rr}", a, link: includeData ? $"#Data!A{e.Row}" : null);
                if (a != "Monitor") Fill(wm, $"O{rr}", a == "Investigate" ? "F4CCCC" : REC);
            }
            if (em.Count > 0) wm.DataBar($"M{E0 + 5}:M{E0 + 4 + em.Count}", "A4C2F4", 0, 1);
            else Put(wm, $"B{E0 + 5}", "No events in this month.");
            wm.Freeze = (5, 1);
            wm.ShowGridLines = false;
        }

        // ---------------- Events
        var we = wb.AddSheet("Events");
        DataTab(we, "All events", "One row per event (from Extreme triggered until Persistence ends), sorted by start time. Use the filter buttons in the header row.", 14, gen);
        var EH = new List<string> { "Start", "End", "Duration (h)", "Direction", "Peak value", "Max |Z|", "Mean |Z| (event)", "Highest state",
                                    "Max materiality score", "Day/Night at start", "Month", "Action" };
        if (includeData) EH.Add("Readings");
        HeaderRow(we, DATA_HDR, 2, EH, width: 16);
        var evSorted = ev.OrderBy(e => e.Start).ToList();
        for (int k = 0; k < evSorted.Count; k++)
        {
            var e = evSorted[k];
            int row = DATA_ROW0 + k;
            object?[] vals = [e.Start, e.End, e.Hours, e.Dir, e.Peak, e.MaxZ, e.MeanZ, e.State, e.Score, e.Dn, mname[e.MK], ActionFor(e.State)];
            string?[] fmts = ["yyyy-mm-dd hh:mm", "yyyy-mm-dd hh:mm", "0.00", null, "0.00", "0.00", "0.00", null, "0.000", null, null, null];
            for (int i = 0; i < vals.Length; i++) Put(we, row, 2 + i, vals[i], F(), fmt: fmts[i], bd: Bd.Box);
            if (includeData) Put(we, row, 14, "View readings", F(10, color: LINK, u: true), link: $"#Data!A{e.Row}");
        }
        we.Freeze = (DATA_ROW0, 2);
        if (ev.Count > 0) we.AutoFilter = $"B{DATA_HDR}:{L(1 + EH.Count)}{DATA_HDR + ev.Count}";
        we.ShowGridLines = false;

        // ---------------- Daily overview
        var wy = wb.AddSheet("Daily overview");
        DataTab(wy, "Daily overview", "One row per day with data. Bars: share of extreme readings (red) and peak materiality (blue).", 13, gen);
        string[] DH = ["Date", "Readings", "Mean value", "Min value", "Max value", "Extreme readings", "Extreme share", "Persistent periods",
                       "Confirmed shift periods", "Abnormal changes", "Material changes", "Max materiality score"];
        HeaderRow(wy, DATA_HDR, 2, DH, width: 13);
        for (int k = 0; k < days.Count; k++)
        {
            var g = days[k].ToList();
            int row = DATA_ROW0 + k;
            double n = g.Count, ext = g.Count(x => x.Ext);
            object?[] vals = [days[k].Key, (int)n, NanMean(g.Select(x => x.V)), NanMin(g.Select(x => x.V)), NanMax(g.Select(x => x.V)), (int)ext, ext / n,
                              g.Count(x => x.State == "Persistent"), g.Count(x => x.Conf), g.Count(x => x.Abn), g.Count(x => x.MatChg), NanMax(g.Select(x => x.Score))];
            string?[] fmts = ["ddd yyyy-mm-dd", null, "0.00", "0.00", "0.00", null, "0.0%", null, null, null, null, "0.000"];
            for (int i = 0; i < vals.Length; i++) Put(wy, row, 2 + i, vals[i], F(), fmt: fmts[i], bd: Bd.Box);
        }
        int last = DATA_HDR + days.Count;
        wy.DataBar($"H{DATA_ROW0}:H{last}", "F4CCCC", 0, null);
        wy.DataBar($"M{DATA_ROW0}:M{last}", "A4C2F4", 0, 1);
        wy.Freeze = (DATA_ROW0, 3);
        wy.Width("B", 16);
        wy.ShowGridLines = false;

        // ---------------- Monthly metrics
        var wmm = wb.AddSheet("Monthly metrics");
        DataTab(wmm, "Monthly metrics", $"Computed from the results by the app. Reading interval: {ivl.ToString("F2", Inv)} minutes (median spacing of the timestamps). " +
                "Rank 1 = the month with the most issues. Gap hours count in the month where the gap starts.", 27, gen);
        string[] MH = ["Month", "Readings", "Days with data", "Mean value", "Min value", "Max value", "Extreme readings", "Extreme share",
                       "Upper extremes", "Lower extremes", "Persistent periods", "Confirmed shift periods", "Sustained deviation (h)",
                       "Confirmed share", "Abnormal changes", "Material changes", "Material changes per day", "Mean materiality score",
                       "Max materiality score", "Max |Z|", "Events", "Data gap hours", "Rank: extreme share", "Rank: sustained (h)",
                       "Rank: material changes/day", "Rank: mean materiality"];
        HeaderRow(wmm, DATA_HDR, 2, MH, width: 14);
        wmm.Height(DATA_HDR, 42);
        for (int k = 0; k < months.Count; k++)
            for (int i = 0; i < MH.Length; i++)
                Put(wmm, DATA_ROW0 + k, 2 + i, MH[i] == "Month" ? mt[months[k]].Label : mt[months[k]][MH[i]], F(), fmt: FMTS.GetValueOrDefault(MH[i], "0"), bd: Bd.Box);
        int ka = DATA_ROW0 + months.Count;
        for (int i = 0; i < MH.Length; i++)
            Put(wmm, ka, 2 + i, MH[i] == "Month" ? "All" : allr.TryGetValue(MH[i], out var av) ? av : null, F(10, true), fmt: FMTS.GetValueOrDefault(MH[i], "0"), bd: Bd.Box);
        wmm.Freeze = (DATA_ROW0, 3);
        wmm.ShowGridLines = false;

        // ---------------- Column descriptor
        var wc = wb.AddSheet("Column descriptor");
        DataTab(wc, "Column descriptor", $"Meaning of every column in {(sourceName.Length > 0 ? sourceName : "the results file")} and the parameters that drive it. Full detail: Statistical calc parameters manual.", 6, gen);
        HeaderRow(wc, DATA_HDR, 2, ["Column", "Meaning", "Driven by", "Step"]);
        for (int k = 0; k < ColumnDescriptor.Length; k++)
        {
            var (a, b, c, e) = ColumnDescriptor[k];
            string[] vals = [a, b, c, e];
            for (int i = 0; i < 4; i++) Put(wc, DATA_ROW0 + k, 2 + i, vals[i], F(), al: Al.Wrap, bd: Bd.Box);
        }
        int r0 = DATA_ROW0 + ColumnDescriptor.Length + 2;
        Put(wc, $"B{r0}", "Settings detected in this results file", F(11, true));
        Put(wc, $"B{r0 + 1}", settingsTxt);
        double[] cw = [3.6, 24, 70, 30, 14];
        for (int i = 0; i < cw.Length; i++) wc.Width(i + 1, cw[i]);
        wc.ShowGridLines = false;

        // ---------------- Data
        if (includeData)
        {
            var wd = wb.AddSheet("Data");
            var cols = rf.Raw.Columns.Select(c => c.Name.Trim()).ToList();
            DataTab(wd, "Data", $"The results file {sourceName} as exported by the app: {d.Count.ToString("N0", Inv)} readings, {cols.Count} columns. Meaning of each column: see Column descriptor.",
                    Math.Min(cols.Count, 16), gen);
            HeaderRow(wd, DATA_HDR, 1, cols);
            wd.Height(DATA_HDR, 30);
            var dateCols = new HashSet<string> { "Timestamp", "EventStartTime", "EventEndTime" };
            var styles = cols.Select(c => dateCols.Contains(c) ? new XStyle { NumberFormat = "yyyy-mm-dd hh:mm" } : null).ToArray();
            var rowsOut = new object?[d.Count][];
            for (int k = 0; k < d.Count; k++)
            {
                var x = d[k];
                var vals = new object?[cols.Count];
                for (int i = 0; i < cols.Count; i++) vals[i] = DataCell(cols[i], x, rf.Raw.Columns[i].Values[x.FileRow]);
                rowsOut[k] = vals;
            }
            wd.Rows(DATA_ROW0, rowsOut, styles);
            for (int i = 1; i <= cols.Count; i++) wd.Width(i, 14);
            wd.Width("A", 18);
            wd.Freeze = (DATA_ROW0, 2);
            wd.AutoFilter = $"A{DATA_HDR}:{L(cols.Count)}{DATA_HDR + d.Count}";
        }
        return wb;
    }

    /// <summary>A Data tab cell as report_xlsx.normalize typed it.</summary>
    static object? DataCell(string col, Reading x, object? raw) => col switch
    {
        "Timestamp" => x.T,
        "Value" => x.V,
        "ExtremeFlag" => x.Ext, "MaterialExtremeFlag" => x.MatExt, "ConfirmedShiftFlag" => x.Conf, "AbnormalChangeFlag" => x.Abn, "MaterialChangeFlag" => x.MatChg,
        "ZScore" or "MaterialityScore" or "MeanZ_event" or "PersistenceCount" or "FrequencyCount" or "LowerLimit" or "UpperLimit" or "MovingAverage"
            or "RollingStdDev" or "ROC" or "ROC_ZScore" => Clean(Py.ToNumber(raw)),
        "EventStartTime" => x.EvStart, "EventEndTime" => x.EvEnd,
        "ExtremeDirection" => x.Dir, "State" => x.State, "Day/Night" => x.Dn,
        _ => raw is double dd && !double.IsFinite(dd) ? null : raw,
    };

    static object? CellValue(JsonNode? n) => n switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.Number => D(v),
        JsonValue v when v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => v.GetValue<bool>(),
        _ => S(n),
    };

    /// <summary>month_detail: the month's readings against the normal range, with the outside temperature and the extremes.</summary>
    static ChartSpec MonthDetail(List<Reading> s, ResultsFile rf, string title, string unit)
    {
        var xs = s.Select(x => x.T.ToOADate()).ToList();
        var all = Enumerable.Range(0, s.Count).ToList();
        ChartSeries Line(string name, Func<int, double> y, string color, double w, bool dashed = false)
        {
            var pick = ReportCharts.Thin(all, y, ReportCharts.MaxLinePoints);
            return new ChartSeries { Name = name, X = pick.Select(i => xs[i]).ToList(), Values = pick.Select(i => double.IsFinite(y(i)) ? (double?)y(i) : null).ToList(), Color = color, LineWidthPt = w, Dashed = dashed };
        }
        var spec = new ChartSpec { Kind = ChartKind.TimeScatter, Title = title, ValueAxisTitle = unit, WidthIn = 12, HeightIn = 3.8, LegendPosition = "b" };
        spec.Series.Add(Line("Value", i => s[i].V, "5F6B77", 0.8));
        spec.Series.Add(Line("Normal range (upper)", i => s[i].Up, "A9B4C2", 0.8, true));
        spec.Series.Add(Line("Normal range (lower)", i => s[i].Lo, "A9B4C2", 0.8, true) with { InLegend = false });
        if (rf.ReferenceColumn is { } refName && AiReportDocx.SameUnits(refName, unit))
        {
            var o = s.Select(x => rf.Num(refName, x.K)).ToArray();
            ReportCharts.InterpolateInside(o, 0, o.Length, 8);
            if (o.Count(double.IsFinite) >= 2) spec.Series.Add(Line(refName, i => o[i], ReportCharts.ReferenceColor, 1.2));
        }
        var up = all.Where(i => s[i].Dir == "upper").ToList();
        var lo = all.Where(i => s[i].Dir == "lower").ToList();
        if (up.Count > 0) spec.Series.Add(new ChartSeries { Name = $"Upper extreme ({up.Count})", X = up.Select(i => xs[i]).ToList(), Values = up.Select(i => (double?)s[i].V).ToList(), Color = ORANGE, Markers = true });
        if (lo.Count > 0) spec.Series.Add(new ChartSeries { Name = $"Lower extreme ({lo.Count})", X = lo.Select(i => xs[i]).ToList(), Values = lo.Select(i => (double?)s[i].V).ToList(), Color = BLUE, Markers = true });
        int cap = spec.Series[0].X!.Count;
        for (int k = 1; k < spec.Series.Count; k++)
            if (spec.Series[k].X!.Count > cap)
            {
                var m = spec.Series[k];
                var pick = Enumerable.Range(0, cap).Select(j => (int)((long)j * m.X!.Count / cap)).ToList();
                spec.Series[k] = m with { X = pick.Select(i => m.X![i]).ToList(), Values = pick.Select(i => m.Values[i]).ToList() };
            }
        var xr = spec.Series.SelectMany(x => x.X!).ToList();
        return spec with
        {
            YRange = ReportCharts.NiceRange(spec.Series.SelectMany(x => x.Values)),
            XRange = xr.Count > 0 ? (xr.Min(), xr.Max()) : null,
        };
    }
}
