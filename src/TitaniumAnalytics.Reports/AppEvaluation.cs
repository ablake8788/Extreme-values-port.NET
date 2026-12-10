using System.Globalization;
using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Reports.Ooxml;
using static TitaniumAnalytics.Reports.Pj;

namespace TitaniumAnalytics.Reports;

/// <summary>
/// app_evaluation.py - "Application Performance Evaluation" report: rates how well the application works on this
/// data as an analytics, forecasting and predictive-maintenance tool, with the evidence from this run.
/// Scores are rule-based (the rules are in the report's appendix).
/// </summary>
public static class AppEvaluation
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const string GREEN = "E6F4EA", YELLOW = "FEF7E0", RED = "FCE8E6", GREY = "F1F3F4";
    static readonly Dictionary<string, string> PRI = new() { ["High"] = RED, ["Medium"] = YELLOW, ["Low"] = GREY };

    static string ScoreFill(double v) => v >= 8 ? GREEN : v >= 5 ? YELLOW : RED;
    static int Clip(double v, int lo = 1, int hi = 10) => (int)Math.Max(lo, Math.Min(hi, Py.RoundInt(v)));

    /// <summary>A score: whole numbers print as "7", averages as "7.5" (Python int / float).</summary>
    public sealed record Score(double Value, bool IsInt, string Why)
    {
        public string Text => IsInt ? ((long)Value).ToString(Inv) : Py.FloatRepr(Value);
    }

    public sealed class Eval
    {
        public int Readings; public double Days; public double ExtremePct; public int Events; public double EventsPerDay; public double ConfirmedPct;
        public bool Daily; public DueDiligence.Summary Dd = new(); public JsonObject Ins = []; public JsonNode? Interval;
        public List<int>? TransitionHours; public double ReadingsInTransitionPct, ExtremesInTransitionPct, EventsInTransitionPct;
        public List<double> ExtremeByHour = [];
        public JsonNode? SameTimePct; public string Method = "";
        public (double ExtremePct, double ExtremesInTransitionPct, double ReadingsInTransitionPct, double Score)? Alt;
        public List<(string Area, Score Score)> Scores = [];
        public double Overall; public double ForecastingPdm;
        public List<(string Label, double Overall, int Readings, Dictionary<string, Score> Scores)>? PerSensor;
        public string DetailLabel = "";
        public List<(string Priority, string Title)> FindingsList => Dd.FindingsList;
    }

    /// <summary>_transition_hours: hours where the typical value changes most from the hour before (and the two after).</summary>
    static List<int> TransitionHours(AnalysisTable t, List<int> rows)
    {
        var med = rows.GroupBy(i => t.Timestamp.Times![i]!.Value.Hour).ToDictionary(g => g.Key, g => Py.Median(g.Select(i => t.Value[i]).Where(v => !double.IsNaN(v))));
        var prof = Enumerable.Range(0, 24).Select(h => med.TryGetValue(h, out var v) ? v : double.NaN).ToArray();
        // interpolate (linear, forward), then bfill, ffill
        int prev = -1;
        for (int h = 0; h < 24; h++)
        {
            if (double.IsNaN(prof[h])) continue;
            if (prev >= 0 && h - prev > 1) for (int j = prev + 1; j < h; j++) prof[j] = prof[prev] + (prof[h] - prof[prev]) * (j - prev) / (h - prev);
            prev = h;
        }
        if (prev >= 0) for (int j = prev + 1; j < 24; j++) prof[j] = prof[prev];
        int first = Array.FindIndex(prof, v => !double.IsNaN(v));
        if (first > 0) for (int j = 0; j < first; j++) prof[j] = prof[first];
        var step = Enumerable.Range(0, 24).Select(h => Math.Abs(prof[h] - (h == 0 ? prof[23] : prof[h - 1]))).ToArray();
        double mx = step.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max();
        if (!(mx > 0)) return [];
        var hours = new SortedSet<int>();
        for (int h = 0; h < 24; h++) if (step[h] >= 0.4 * mx) { hours.Add(h % 24); hours.Add((h + 1) % 24); hours.Add((h + 2) % 24); }
        return hours.ToList();
    }

    static double AnomalyScore(double extInTr, double rdInTr, double extPct)
    {
        double excess = Math.Max(0.0, extInTr - rdInTr) / Math.Max(100 - rdInTr, 1);
        return Math.Min(9.0, 10 - 8 * excess - (extPct > 10 ? 1 : 0));
    }

    static string F0(double v) => Stats.Fixed(v, 0, false);
    static string F1(double v) => Stats.Fixed(v, 1, false);

    public static Eval Evaluate(TimeAxis timestamps, double[] values, AnalysisResult result, ExtremeParams ext, ChangeParams chg, MaterialityWeights w, string units = "")
    {
        var parts = ExtremeChangeEngine.SplitByGroup(timestamps, values, result);
        if (parts.Count > 0) return EvaluateSensors(parts, ext, chg, w, units);
        var t = result.Table;
        var rows = Enumerable.Range(0, t.Count).Where(i => t.Timestamp.Times?[i] is not null).ToList();
        var ins = TrendInsights.Compute(t, units);
        var (_, dd) = DueDiligence.Build(timestamps, values, result, ext, chg, w, units: units);
        int n = rows.Count;
        double extPct = n > 0 ? 100 * (rows.Count(i => t.ExtremeFlag[i]) / (double)n) : 0.0;
        DateTime tmin = n > 0 ? rows.Min(i => t.Timestamp.Times![i]!.Value) : default, tmax = n > 0 ? rows.Max(i => t.Timestamp.Times![i]!.Value) : default;
        double days = Math.Max((tmax - tmin).TotalSeconds / 86400, 1);
        int events = rows.Count(i => t.State[i] == "Extreme triggered");
        double confPct = n > 0 ? 100 * (rows.Count(i => t.State[i] == "Confirmed/Materialized Shift") / (double)n) : 0.0;
        bool daily = Truthy(ins["daily_data"]);
        var m = new Eval
        {
            Readings = n, Days = days, ExtremePct = extPct, Events = events, EventsPerDay = events / days, ConfirmedPct = confPct, Daily = daily,
            Dd = dd, Ins = ins, Interval = ins["interval_minutes"]?.DeepClone(), Method = ext.BaselineMethod,
        };
        int Hour(int i) => t.Timestamp.Times![i]!.Value.Hour;
        if (!daily)
        {
            var trans = TransitionHours(t, rows);
            var inTr = rows.Where(i => trans.Contains(Hour(i))).ToList();
            int extTotal = rows.Count(i => t.ExtremeFlag[i]);
            m.TransitionHours = trans;
            m.ReadingsInTransitionPct = trans.Count > 0 && n > 0 ? 100 * (inTr.Count / (double)n) : 0.0;
            m.ExtremesInTransitionPct = trans.Count > 0 ? 100 * (inTr.Count(i => t.ExtremeFlag[i]) / (double)Math.Max(extTotal, 1)) : 0.0;
            var ev = rows.Where(i => t.State[i] == "Extreme triggered").ToList();
            m.EventsInTransitionPct = ev.Count > 0 && trans.Count > 0 ? 100 * (ev.Count(i => trans.Contains(Hour(i))) / (double)ev.Count) : 0.0;
            m.ExtremeByHour = Enumerable.Range(0, 24).Select(h => { var hr = rows.Where(i => Hour(i) == h).ToList(); return hr.Count > 0 ? 100 * (hr.Count(i => t.ExtremeFlag[i]) / (double)hr.Count) : 0.0; }).ToList();
        }
        m.SameTimePct = O(ins, "same_time")["flag_pct"]?.DeepClone();
        // what the schedule-aware baseline would give on the same data (when another method was used)
        if (!daily && m.TransitionHours is { Count: > 0 } th && ext.BaselineMethod != "sametime" && days >= 21)
        {
            try
            {
                var alt = ExtremeChangeEngine.RunAnalysis(timestamps, values, ext with { BaselineMethod = "sametime" }, chg, w);
                var at = alt.Table;
                var ar = Enumerable.Range(0, at.Count).Where(i => at.Timestamp.Times?[i] is not null).ToList();
                var aIn = ar.Where(i => th.Contains(at.Timestamp.Times![i]!.Value.Hour)).ToList();
                int af = ar.Count(i => at.ExtremeFlag[i]);
                double ep = 100 * (at.ExtremeFlag.Count(f => f) / (double)Math.Max(at.Count, 1));
                double eit = 100 * (aIn.Count(i => at.ExtremeFlag[i]) / (double)Math.Max(af, 1));
                double rit = 100 * (aIn.Count / (double)Math.Max(ar.Count, 1));
                m.Alt = (ep, eit, rit, AnomalyScore(eit, rit, ep));
            }
            catch (Exception) { m.Alt = null; }
        }

        // ---------------- scores (rules in the appendix)
        var S = new List<(string, Score)>();
        S.Add(("Calculation accuracy", new Score(dd.CalculationsOk ? 10 : Clip(10 - dd.Differences, 2), true,
            "Independent recalculation: " + (dd.CalculationsOk ? "no differences" : $"{dd.Differences} check(s) differ"))));
        S.Add(("Transparency", new Score(9, true, "Every flag traces to a stated rule, window and threshold")));
        var dq = dd.FindingsList.Where(f => !f.Title.StartsWith("AI report")).ToList();
        int hi = dq.Count(f => f.Priority == "High"), me = dq.Count(f => f.Priority == "Medium");
        S.Add(("Data quality (this file)", new Score(Clip(10 - 2.5 * hi - 1 * me, 2), true, hi > 0 || me > 0 ? $"{hi} high and {me} medium data findings" : "No data problems found")));
        bool same = ext.BaselineMethod == "sametime";
        double a; string why;
        if (!daily && m.TransitionHours is { Count: > 0 })
        {
            a = AnomalyScore(m.ExtremesInTransitionPct, m.ReadingsInTransitionPct, extPct);
            why = $"{F0(m.ExtremesInTransitionPct)}% of Extreme flags fall in schedule-transition hours ({F0(m.ReadingsInTransitionPct)}% of readings); {F1(extPct)}% of readings flagged"
                  + (same ? "; schedule-aware baseline" : "");
        }
        else
        {
            a = Math.Min(9, 8 + (same ? 1 : 0) - (extPct > 10 ? 2 : 0) - (extPct > 20 ? 1 : 0));
            why = $"{F1(extPct)}% of readings flagged Extreme" + (same ? "; same-weekday baseline" : "");
        }
        S.Add(("Anomaly detection on this data", new Score(Clip(a, 2), true, why)));
        if (!daily)
            S.Add(("Context awareness", same ? new Score(7, true, "Flags compare with the same weekday and time (schedule-aware); no outdoor temperature or setpoint")
                                             : new Score(6, true, "Same-time comparison and hour-of-day AI report; no outdoor temperature or setpoint")));
        else
            S.Add(("Context awareness", same ? new Score(5, true, "Daily data compared with the same weekday; hour-of-day parts do not apply")
                                             : new Score(4, true, "Daily data: no seasonal baseline; hour-of-day parts do not apply")));
        var fc = O(ins, "forecast");
        var vals = rows.Select(i => t.Value[i]).Where(v => !double.IsNaN(v)).ToList();
        double sd = vals.Count > 1 ? Py.Std(vals, 1) : 0.0;
        if (Truthy(fc["available"]) && sd > 0)
        {
            double ratio = (D(fc["typical_error"]) ?? 0) / sd;
            var bt = O(fc, "backtest");
            bool tested = S2(fc["engine"]) == "tested" && (D(bt["coverage_pct"]) ?? 0) >= 95 && A(fc, "horizon").Count >= 7;
            S.Add(("Forecasting", new Score(Clip(3 + 4 * (1 - ratio) + (tested ? 1 : 0), 2, tested ? 8 : 7), true,
                $"Typical next-day error {Str(fc["typical_error"])}{units} ({F0(100 * ratio)}% of the data's spread)"
                + (tested ? $"; tested on {Str(bt["test_days"])} past days, {(D(bt["improvement_pct"]) is { } ip ? Stats.SignedG(ip) : "None")}% vs yesterday, range held {Str(bt["coverage_pct"])}%, 7-day forecast"
                          : "; rule-based, not tested on past days"))));
        }
        else S.Add(("Forecasting", new Score(1, true, Truthy(fc["reason"]) ? S2(fc["reason"]) : "No forecast available")));
        var months = Objs(ins, "monthly").Where(r => Truthy(r["full"])).ToList();
        var sig = A(ins, "signals");
        var h = O(ins, "health");
        bool hasHealth = Truthy(O(h, "recovery")["available"]) || Truthy(O(h, "cycles")["available"]);
        bool hasTests = Truthy(h["tested"]);
        int pdm = 3 + (months.Count > 0 ? 1 : 0) + (months.Count >= 13 ? 1 : 0) + (sig.Count > 0 ? 1 : 0) + (hasHealth ? 1 : 0) + (hasTests ? 1 : 0);
        S.Add(("Predictive maintenance", new Score(Clip(pdm, 1, 8), true, $"{months.Count} full months of trends, {sig.Count} signal(s)"
            + (hasHealth ? "; equipment health (recovery, cycling)" : "") + (hasTests ? $"; {Str(h["tested"])} health trend tests with projections" : "")
            + (months.Count >= 13 ? "; year-on-year comparison" : "") + "; rule-based")));
        S.Add(("Reports and usability", new Score(8, true, "Word / Excel reports, due diligence, trends report, questions, 3D charts, print")));
        m.Scores = S;
        m.Overall = Py.RoundPy(S.Average(x => x.Item2.Value), 1);
        m.ForecastingPdm = Py.RoundPy((Get(S, "Forecasting").Value + Get(S, "Predictive maintenance").Value) / 2, 1);
        return m;
    }

    static string S2(JsonNode? n) => Pj.S(n);
    static Score Get(List<(string Area, Score Score)> s, string area) => s.First(x => x.Area == area).Score;

    static Eval EvaluateSensors(List<(string Label, TimeAxis Times, double[] Values, AnalysisResult Result)> parts, ExtremeParams ext, ChangeParams chg, MaterialityWeights w, string units)
    {
        var ms = parts.Select(p => (p.Label, M: Evaluate(p.Times, p.Values, p.Result, ext, chg, w, units))).ToList();
        var main = ms.OrderByDescending(x => x.M.Readings).First();       // details: the sensor with most readings (first on a tie)
        var m = main.M;
        static string Short(string lab) => lab.Split(" · ")[0];
        var S = new List<(string, Score)>();
        foreach (var (area, _) in main.M.Scores)
            S.Add((area, new Score(Py.RoundPy(ms.Average(x => Get(x.M.Scores, area).Value), 1), false,
                                   string.Join(" | ", ms.Select(x => $"{Short(x.Label)}: {Get(x.M.Scores, area).Why}")))));
        var dds = ms.Select(x => x.M.Dd).ToList();
        var outE = new Eval
        {
            Readings = ms.Sum(x => x.M.Readings), Days = m.Days, ExtremePct = m.ExtremePct, Events = m.Events, EventsPerDay = m.EventsPerDay, ConfirmedPct = m.ConfirmedPct,
            Daily = m.Daily, Ins = m.Ins, Interval = m.Interval, TransitionHours = m.TransitionHours, ReadingsInTransitionPct = m.ReadingsInTransitionPct,
            ExtremesInTransitionPct = m.ExtremesInTransitionPct, EventsInTransitionPct = m.EventsInTransitionPct, ExtremeByHour = m.ExtremeByHour,
            SameTimePct = m.SameTimePct, Method = m.Method, Alt = m.Alt, Scores = S,
            Dd = new DueDiligence.Summary
            {
                CalculationsOk = dds.All(d => d.CalculationsOk), Differences = dds.Sum(d => d.Differences),
                FindingsList = ms.SelectMany(x => x.M.Dd.FindingsList.Select(f => (f.Priority, $"{Short(x.Label)}: {f.Title}"))).ToList(),
            },
            DetailLabel = main.Label,
        };
        outE.Overall = Py.RoundPy(S.Average(x => x.Item2.Value), 1);
        outE.ForecastingPdm = Py.RoundPy((Get(S, "Forecasting").Value + Get(S, "Predictive maintenance").Value) / 2, 1);
        outE.PerSensor = ms.Select(x => (x.Label, x.M.Overall, x.M.Readings, x.M.Scores.ToDictionary(s => s.Area, s => s.Score))).ToList();
        return outE;
    }

    // ------------------------------------------------------------------ document
    public static (DocxBuilder Doc, Dictionary<string, object?> Summary) Build(TimeAxis timestamps, double[] values, AnalysisResult result, ExtremeParams ext, ChangeParams chg,
                                                                               MaterialityWeights w, string location = "", string units = "", string sourceName = "",
                                                                               string valueColumn = "Value", string buildInfo = "", DateTime? now = null)
    {
        var m = Evaluate(timestamps, values, result, ext, chg, w, units);
        var ins = m.Ins; var S = m.Scores; var dd = m.Dd;
        string u = units ?? "";
        var per = A(ins, "period");
        string p0 = per.Count > 0 ? Pj.S(per[0]) : "", p1 = per.Count > 1 ? Pj.S(per[1]) : "";
        string loc = location.Length > 0 ? location : valueColumn;
        var B = new DocxBuilder();
        B.TitleBlock("Application Performance Evaluation", "Analytics, forecasting and predictive maintenance",
                     $"{loc}{(u.Length > 0 ? $" ({u})" : "")}  |  {Cut(p0, 10)} to {Cut(p1, 10)}  |  {m.Readings.ToString("N0", Inv)} readings"
                     + (Truthy(m.Interval) ? $", every {G(m.Interval)} min" : "") + (buildInfo.Length > 0 ? $"  |  {buildInfo}" : ""));
        B.Footer($"Application performance evaluation  |  {loc}");

        // verdict
        B.H1("Verdict");
        bool calcOk = dd.CalculationsOk;
        string lead = calcOk ? "Titanium Analytics is an accurate, transparent anomaly detector on this data" : "The calculations on this data need checking";
        string pdmTxt = m.ForecastingPdm < 5 ? "an early-stage forecasting and predictive-maintenance tool"
                      : m.ForecastingPdm < 6.5 ? "a useful basic forecasting and predictive-maintenance tool" : "a solid rule-based forecasting and condition-monitoring tool";
        B.P($"{lead}, and {pdmTxt} (about {Py.FloatRepr(m.ForecastingPdm)}/10). Overall score {Py.FloatRepr(m.Overall)}/10.");
        var reasons = new List<string>();
        if (!m.Daily && m.TransitionHours is { Count: > 0 } && m.ExtremesInTransitionPct > m.ReadingsInTransitionPct + 15)
            reasons.Add($"{F0(m.ExtremesInTransitionPct)}% of Extreme flags come from the regular schedule changes");
        var signals = Objs(ins, "signals").ToList();
        if (signals.Count > 0) reasons.Add($"{signals.Count} trend signal(s) found, led by: {Pj.S(signals[0]["title"]).ToLowerInvariant()}");
        var fc = O(ins, "forecast");
        if (Truthy(fc["available"])) reasons.Add($"a simple next-day forecast is within about {Str(fc["typical_error"])}{u} on average");
        if (reasons.Count > 0) B.P("On this run: " + string.Join("; ", reasons) + ".");
        var vrows = S.Select(x => (IReadOnlyList<string?>)[x.Area, x.Score.Text, x.Score.Why]).ToList();
        vrows.Add(["Overall", Py.FloatRepr(m.Overall), "Average of the areas above"]);
        var vfill = S.Select(x => x.Score.Value).Append(m.Overall).ToList();
        B.Table(["Area", "Score /10", "Why (this run)"], vrows, [2.0, 0.8, 3.7], firstColBold: true, fill: (r, c) => c == 1 ? ScoreFill(vfill[r]) : null);
        if (m.PerSensor is { } ps)
        {
            B.P("This file holds several sensors. Each sensor was analysed, recalculated and scored on its own; the scores above are the average over the sensors (each sensor's reason after its name).",
                size: 9.5, color: DocxBuilder.Muted, italic: true);
            var areas = S.Select(x => x.Area).ToList();
            var shortArea = new Dictionary<string, string>
            {
                ["Calculation accuracy"] = "Calc.", ["Transparency"] = "Transp.", ["Data quality (this file)"] = "Data", ["Anomaly detection on this data"] = "Anomaly",
                ["Context awareness"] = "Context", ["Forecasting"] = "Forecast", ["Predictive maintenance"] = "PdM", ["Reports and usability"] = "Reports",
            };
            var head = new List<string> { "Sensor" };
            head.AddRange(areas.Select(a => shortArea.GetValueOrDefault(a, a)));
            head.Add("Overall");
            B.Table(head, ps.Select(p => (IReadOnlyList<string?>)new[] { p.Label }.Concat(areas.Select(a => Py.FormatG(p.Scores[a].Value))).Append(Py.FormatG(p.Overall)).ToList()),
                    new[] { 1.9 }.Concat(Enumerable.Repeat(0.48, areas.Count)).Append(0.6).ToList(), firstColBold: true,
                    fill: (r, c) => c == 0 ? null : ScoreFill(c == areas.Count + 1 ? ps[r].Overall : ps[r].Scores[areas[c - 1]].Value));
            B.P($"Sections 1-5 below show the details of {m.DetailLabel} (the sensor with the most readings).", size: 9.5, color: DocxBuilder.Muted, italic: true);
        }

        // 1 what was evaluated
        B.H1("1. What was evaluated");
        B.Kv(
        [
            ["Source", sourceName.Length > 0 ? sourceName : "Current analysis"], ["Series", valueColumn], ["Period", $"{p0} to {p1}"],
            ["Readings", m.Readings.ToString("N0", Inv) + (Truthy(m.Interval) ? $", typical interval {G(m.Interval)} min" : "")],
            ["Settings", $"{ext.BaselineMethod}, Window {ext.Window}, K_E {Py.FloatRepr(ext.KE)}, K_P {Py.FloatRepr(ext.KP)}, N_P {ext.NP}, N_M {ext.NM}, " +
                         $"K_M {Py.FloatRepr(ext.KM)}; ROC {chg.RocWindow}/{chg.RocBaselineWindow}, ROC_K {Py.FloatRepr(chg.RocK)}; Max time gap {Py.FormatG(ext.MaxGapMinutes)} min"],
            ["Method", "The analysis was re-run, recalculated independently (due diligence), and its flags, trends and forecast error were measured on this data. Scores follow the rules in the appendix."],
        ]);

        // 2 strengths
        B.H1("2. What the application does well here");
        B.Bullet(calcOk ? "no differences in an independent recalculation of every result." : $"{dd.Differences} check(s) differ in the independent recalculation - see the due diligence report.", "Calculations: ");
        B.Bullet("every flag shows the rule, window and threshold behind it.", "Transparency: ");
        var dqTitles = dd.FindingsList.Where(f => !f.Title.StartsWith("AI report")).Select(f => f.Title).ToList();
        B.Bullet(dqTitles.Count > 0 ? "found " + string.Join(", ", dqTitles.Take(4).Select(x => x.ToLowerInvariant())) + "." : "no data problems in this file.", "Data checks: ");
        if (m.SameTimePct is not null)
            B.Bullet($"against the same weekday and time over the previous 4 weeks, {Str(m.SameTimePct)}% of readings stand out (the analysis flags {F1(m.ExtremePct)}%).", "Same-time comparison: ");
        if (signals.Count > 0) B.Bullet($"{signals.Count} signal(s) with priority, e.g. \"{Pj.S(signals[0]["text"])}\"", "Trend signals: ");

        // 3 schedule / flags
        if (!m.Daily && m.TransitionHours is { Count: > 0 } th)
        {
            B.H1("3. How many flags come from the regular schedule");
            string hrs = string.Join(", ", th);
            if (m.Method == "sametime")
                B.P($"The analysis compares each reading with the same weekday and time over the previous {ext.SameTimeWeeks} weeks (schedule-aware baseline), so the regular schedule changes (around hours {hrs}) are normal unless they differ from previous weeks.");
            else
                B.P($"The analysis compares each reading with the previous {ext.Window} readings. Regular schedule changes (around hours {hrs}) then look abnormal.");
            B.Chart(new ChartSpec
            {
                Kind = ChartKind.Column, Title = "Extreme flags by hour of day (orange = schedule-transition hours)", Legend = false, WidthIn = 6.2, HeightIn = 2.6,
                Categories = Enumerable.Range(0, 24).Select(x => x.ToString(Inv)).ToList(), ValueAxisTitle = "% flagged Extreme",
                Series = [new ChartSeries { Name = "% flagged Extreme", Values = m.ExtremeByHour.Select(v => (double?)v).ToList(), Color = "7BAAF7",
                                            PointColors = Enumerable.Range(0, 24).Select(x => th.Contains(x) ? "EB6834" : "7BAAF7").ToList() }],
            });
            B.Table(["Measure", "Value"],
            [
                ["Readings in schedule-transition hours", $"{F0(m.ReadingsInTransitionPct)}%"],
                ["Extreme flags in those hours", $"{F0(m.ExtremesInTransitionPct)}%"],
                ["Events per day", $"{F1(m.EventsPerDay)} ({F0(m.EventsInTransitionPct)}% start at a transition)"],
                ["Readings in a Confirmed/Materialized Shift", $"{F0(m.ConfirmedPct)}%"],
                ["Flagged against the same weekday and time (previous 4 weeks)", $"{Str(m.SameTimePct)}% (analysis: {F1(m.ExtremePct)}%)"],
            ], [4.0, 2.5], firstColBold: true);
            if (m.Alt is { } alt)
                B.P($"With the Same weekday & time baseline on this data: {F1(alt.ExtremePct)}% of readings flagged, {F0(alt.ExtremesInTransitionPct)}% of them in schedule-transition hours " +
                    $"({F0(alt.ReadingsInTransitionPct)}% of readings) - anomaly-detection score about {F0(alt.Score)}/10 instead of {F0(Get(S, "Anomaly detection on this data").Value)}. Choose it under Baseline method to use it.",
                    boldLead: "Schedule-aware alternative: ");
        }
        else
        {
            B.H1("3. Flags on this data");
            B.P($"{F1(m.ExtremePct)}% of readings are flagged Extreme and {F0(m.ConfirmedPct)}% are in a Confirmed/Materialized Shift; {Stats.Fixed(m.EventsPerDay, 2, false)} events per day. " +
                "With one reading per day there is no daily schedule; seasonal changes are the main source of flags.");
        }

        // 4 trends
        B.H1("4. Trends and maintenance signals");
        foreach (var ch in ReportCharts.Monthly(ins, u)) B.Chart(ch);
        if (signals.Count > 0)
            B.Table(["Priority", "Signal", "Detail"], signals.Select(s => (IReadOnlyList<string?>)[Pj.S(s["priority"]), Pj.S(s["title"]), Pj.S(s["text"])]), [0.8, 1.6, 4.1],
                    fill: (r, c) => c == 0 ? PRI.GetValueOrDefault(Pj.S(signals[r]["priority"]), GREY) : null);
        else B.P("No year-on-year changes, rising oscillation, stuck or missing data or early warnings were found.");
        var h = O(ins, "health");
        var rec = O(h, "recovery"); var cyc = O(h, "cycles");
        var tt = Objs(h, "trend_tests").ToList();
        if (Truthy(rec["available"]) || Truthy(cyc["available"]) || tt.Count > 0)
        {
            B.H2("Equipment health");
            var rowsH = new List<IReadOnlyList<string?>>();
            if (Truthy(rec["available"]))
            {
                rowsH.Add(["Morning recovery time (median)", $"{G(rec["median_min"])} min overall, {(Truthy(rec["last_30_days_median_min"]) ? Str(rec["last_30_days_median_min"]) : "-")} min in the last 30 days"]);
                rowsH.Add(["Recovery rate (median)", $"{Str(rec["median_rate_per_h"])}{u}/h; setback depth {Str(rec["median_depth"])}{u}"]);
                rowsH.Add(["Not recovered by noon", $"{G(rec["not_recovered_pct"])}% of scheduled days ({Str(rec["last_30_days_not_recovered_pct"])}% in the last 30 days)"]);
            }
            if (Truthy(cyc["available"])) rowsH.Add(["Significant cycles per day", $"{G(cyc["per_day_overall"])} (moves of {G(cyc["threshold"])}{u} or more)"]);
            var hs = O(h, "health_score");
            if (Truthy(hs["available"]))
                rowsH.Insert(0, ["Health score (vs the same months a year earlier)", $"{G(hs["average_last_3"])}/100 over the last 3 months - {Str(hs["status"])}"
                    + (Truthy(hs["main_cause"]) ? $"; main cause: {Str(hs["main_cause"])}" : "") + (Truthy(hs["projection"]) ? $"; {Str(hs["projection"]!["text"])}" : "")]);
            if (rowsH.Count > 0) B.Table(["Measure", "Value"], rowsH, [2.6, 3.9], firstColBold: true);
            if (tt.Count > 0)
            {
                B.Table(["Measure", "Trend", "Per month", "p", "Outlook"],
                        tt.Select(x => (IReadOnlyList<string?>)[Str(x["measure"]), Str(x["direction"]), $"{Stats.SignedG(D(x["slope_per_month"]) ?? 0)} {Pj.S(x["unit"])}".Trim(),
                            Stats.Fixed(D(x["p_value"]) ?? 0, 3, false), Truthy(x["worsening"]) ? (x["projection"] is JsonObject pj && pj["text"] is { } tx ? Str(tx) : "-") : "-"]),
                        [1.9, 0.9, 0.9, 0.6, 2.2],
                        fill: (r, c) => c == 1 && Truthy(tt[r]["worsening"]) ? PRI.GetValueOrDefault(Pj.S(tt[r]["priority"]), GREY) : null);
                B.P("Mann-Kendall trend test and Theil-Sen slope on the full months; significant at p < 0.05. Monthly data has seasons, so compare a trend with the year-on-year figures.",
                    size: 8.5, color: DocxBuilder.Muted, italic: true);
            }
        }

        // 5 forecasting
        B.H1("5. Forecasting");
        if (Truthy(fc["available"]))
        {
            if (ReportCharts.ForecastErrors(fc, u) is { } cf) B.Chart(cf with { WidthIn = 5.4 });
            B.P(Forecasting.Describe(fc, u) + $" Early warnings ({Str(fc["min_run"])}+ readings in a row outside the range) in the last 7 days: {Str(fc["warning_runs"])}.");
            var hz = Objs(fc, "horizon").ToList();
            if (hz.Count > 0)
                B.Table(new[] { "Days ahead" }.Concat(hz.Select(x => Str(x["day"]))).ToList(),
                        [new[] { "Typical error" + (u.Length > 0 ? $" ({u})" : "") }.Concat(hz.Select(x => Str(x["typical_error"]))).ToList(),
                         new[] { "Range ±" + (u.Length > 0 ? $" ({u})" : "") }.Concat(hz.Select(x => Str(x["range_plus_minus"]))).ToList()],
                        new[] { 1.6 }.Concat(Enumerable.Repeat(0.7, hz.Count)).ToList(), firstColBold: true);
            B.P("The rest of the error comes from what past readings cannot show - outdoor temperature and setpoint or schedule changes. Adding an outdoor temperature column is the next step for a tighter forecast.",
                size: 9, color: DocxBuilder.Muted, italic: true);
        }
        else B.P(Truthy(fc["reason"]) ? Pj.S(fc["reason"]) : "Not enough history for a forecast.");

        // 6 roadmap
        B.H1("6. Roadmap for this data");
        var road = new List<string[]>();
        if (!m.Daily && m.TransitionHours is { Count: > 0 } && m.Method != "sametime" && m.ExtremesInTransitionPct > m.ReadingsInTransitionPct + 15)
            road.Add(["High", "Use the schedule-aware baseline", "Choose Baseline method = Same weekday & time (already in the app); removes most schedule flags"
                      + (m.Alt is { } al ? $" ({F1(al.ExtremePct)}% flagged instead of {F1(m.ExtremePct)}%)" : "")]);
        if (m.Daily) road.Add(["High", "Seasonal baseline for daily data", "Compare with the same season / weekday; skip hour-of-day analysis"]);
        if (dd.FindingsList.Any(f => f.Title.StartsWith("Data outage") || f.Title.StartsWith("Flat") || f.Title.StartsWith("Stuck") || f.Title.Contains("gap")))
            road.Add(["High", "Data-quality gating", "Exclude outages, stuck and missing periods from the baseline and from alerts"]);
        road.Add(["Medium", "Weather in the forecast", $"Add outdoor temperature (a column or a weather service) to narrow the expected range (±{(fc["range_plus_minus"] is { } rp ? Str(rp) : "-")}{u})"]);
        road.Add(["Medium", "Trend alerts", tt.Count > 0 ? "Send an e-mail when a health trend worsens (the trends and tests are calculated now)" : "Score each unit monthly; alert on worsening trends, not single readings"]);
        road.Add(["Medium", "Feedback buttons", "\"Real fault / false alarm\" to measure accuracy and tune thresholds per site"]);
        road.Add(["Low", "More signals", "Setpoint, fan status, valve position, outdoor temperature, energy"]);
        B.Table(["Priority", "Addition", "What it gives"], road.Select(r => (IReadOnlyList<string?>)r), [0.8, 1.9, 3.8], fill: (r, c) => c == 0 ? PRI[road[r][0]] : null);

        // 7 limits
        B.H1("7. Limits of this evaluation");
        B.Bullet("One series: without setpoint, equipment status or outdoor temperature the app can show that something changed, not why.");
        B.Bullet("Scores are rule-based assessments from this run (appendix), not measured benchmarks; confirm signals against the building system and site logs.");
        if (m.Daily) B.Bullet("Daily data: hour-of-day and Day/Night parts of the AI report do not apply.");

        B.H1("Final conclusion");
        B.P((calcOk ? "The processing logic is sound on this data: calculations are exact, flags are explainable and data problems are reported. "
                    : "Calculation differences were found and must be explained first. ")
            + $"As a forecasting and predictive-maintenance tool it scores about {Py.FloatRepr(m.ForecastingPdm)}/10 here"
            + (Truthy(fc["available"]) ? $"; the next-day forecast is within about {Str(fc["typical_error"])}{u}" : "")
            + ". The roadmap above lists what would add the most for this data.");

        B.H1("Appendix: how the scores are set");
        B.Table(["Area", "Rule"],
        [
            ["Calculation accuracy", "10 with no differences in the independent recalculation, minus 1 per differing check"],
            ["Transparency", "9 - every flag is rule-based and explained"],
            ["Data quality (this file)", "10 minus 2.5 per high and 1 per medium data finding"],
            ["Anomaly detection", "Sub-daily: 10 minus 8 x the excess share of Extreme flags in schedule-transition hours, minus 1 if over 10% flagged. Daily: 8 (+1 with the same-weekday baseline), minus 2 above 10% and 1 more above 20% flagged. At most 9: accuracy against confirmed faults is not known"],
            ["Context awareness", "6 for sub-daily data (same-time comparison, hour-of-day report), 7 when the flags use the schedule-aware baseline; 4 for daily data, 5 with the same-weekday baseline"],
            ["Forecasting", "3 + 4 x (1 - typical next-day error / spread of the data), between 2 and 7; +1 (at most 8) when the forecast is tested on past days it played no part in choosing, its range holds 95%+ of those readings and it forecasts 7 days ahead"],
            ["Predictive maintenance", "3, +1 with monthly trends, +1 with 13+ months (year on year), +1 with signals, +1 with equipment health measures (recovery time / cycling), +1 with health trend tests and projections; at most 8 (rule-based, no failure history)"],
            ["Reports and usability", "8"],
        ], [1.8, 4.7], firstColBold: true);
        B.P($"Generated {(now ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", Inv)} by the Extreme & Change Analytics Lab.", size: 9, color: DocxBuilder.Muted, italic: true);
        var summary = new Dictionary<string, object?>
        {
            ["overall"] = m.Overall, ["forecasting_pdm"] = m.ForecastingPdm,
            ["scores"] = S.ToDictionary(x => x.Area, x => (object?)(x.Score.IsInt ? (long)x.Score.Value : x.Score.Value)),
            ["score_list"] = S.Select(x => new object?[] { x.Area, x.Score.IsInt ? (long)x.Score.Value : x.Score.Value }).ToList(),
            ["signals"] = signals.Count, ["calculations_ok"] = calcOk,
        };
        return (B, summary);
    }

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;
}
