using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Reports.Ooxml;
using static TitaniumAnalytics.Reports.Pj;

namespace TitaniumAnalytics.Reports;

/// <summary>One question asked in the panel and its answer.</summary>
public sealed record QaItem(string Question, string Answer, string Source, string Model);

/// <summary>
/// trends_report.py - Word report for the "Trends, forecast and questions" panel:
/// Summary, 1 Signals, 2 Monthly figures (+ charts), 3 Equipment health, 4 Next-day range and early warnings,
/// 5 Same weekday and time, 6 Questions and answers, Notes. All figures come from TrendInsights.Compute.
/// </summary>
public static class TrendsReport
{
    public sealed record Options
    {
        public string Location { get; init; } = "";
        public string Units { get; init; } = "";
        public string SourceName { get; init; } = "";
        public string ValueColumn { get; init; } = "Value";
        public string BuildInfo { get; init; } = "";
        public IReadOnlyList<QaItem> Qa { get; init; } = [];
        public IReadOnlyList<SeriesInfo> Series { get; init; } = [];
        /// <summary>The readings chart, one colour per site / SensorID (only for "All sites" files).</summary>
        public ChartSpec? SeriesChart { get; init; }
    }

    static string Head(string name, string u) => u.Length > 0 ? $"{name} ({u})" : name;

    public static DocxBuilder Build(JsonObject ins, Options o)
    {
        string u = o.Units ?? "";
        string loc = o.Location.Length > 0 ? o.Location : o.ValueColumn;
        var per = A(ins, "period");
        string p0 = per.Count > 0 ? S(per[0]) : "", p1 = per.Count > 1 ? S(per[1]) : "";
        var fc = O(ins, "forecast");
        var sig = Objs(ins, "signals").ToList();
        var rows = Objs(ins, "monthly").ToList();
        bool daily = Truthy(ins["daily_data"]);
        var qa = o.Qa.Where(x => x.Question.Trim().Length > 0).ToList();

        var B = new DocxBuilder();
        string info = $"{loc}{(u.Length > 0 ? $" ({u})" : "")}  |  {Cut(p0, 10)} to {Cut(p1, 10)}"
                      + (Truthy(ins["interval_minutes"]) ? $"  |  every {G(ins["interval_minutes"])} min" : "")
                      + (o.BuildInfo.Length > 0 ? $"  |  {o.BuildInfo}" : "");
        B.TitleBlock("Trends, Forecast and Questions", "Monthly figures, next-day expected range, early warnings and signals", info);
        B.Footer($"Trends, forecast and questions  |  {loc}");

        if (!Truthy(ins["available"]))
        {
            B.H1("Not available");
            B.P(Truthy(ins["reason"]) ? S(ins["reason"]) : "Trends could not be calculated for this data.");
            return B;
        }

        // summary
        B.H1("Summary");
        int high = sig.Count(s => S(s["priority"]).ToLowerInvariant() == "high");
        var bt = O(fc, "backtest");
        var health = O(ins, "health");
        var hs = O(health, "health_score");
        string fcText = Truthy(fc["available"])
            ? $"{Str(fc["method"])}, typical error {Str(fc["typical_error"])}{u}"
              + (bt["improvement_pct"] is { } imp && D(imp) is { } impv ? $" ({Stats.SignedG(impv)}% vs yesterday, tested on past days)" : "")
              + $", range ±{Str(fc["range_plus_minus"])}{u}, {(fc["warning_runs"] is { } wr ? Str(wr) : "0")} early warning(s) in the last 7 days"
            : Truthy(fc["reason"]) ? S(fc["reason"]) : "Not available";
        B.Kv(
        [
            ["Source", o.SourceName.Length > 0 ? o.SourceName : "Current analysis"],
            ["Series", o.ValueColumn],
            ["Period", $"{p0} to {p1}"],
            ["Data", (daily ? "Daily values" : $"Readings every {(Truthy(ins["interval_minutes"]) ? Str(ins["interval_minutes"]) : "-")} min") + $", {rows.Count} month(s)"],
            ["Signals", $"{sig.Count} found" + (high > 0 ? $", {high} high priority" : "")],
            ["Next-day forecast", fcText],
            ["Health score", Truthy(hs["available"]) ? $"{G(hs["average_last_3"])}/100 over the last 3 months - {Str(hs["status"])}" : "Not available for this data"],
            ["Questions", qa.Count > 0 ? $"{qa.Count} asked" : "None asked"],
        ]);
        if (o.Series.Count > 0)
        {
            B.Kv(o.Series.Select((g, i) => (IReadOnlyList<string?>)
            [
                $"Sensor {i + 1}",
                (g.Group.Length > 0 ? g.Group : "-")
                + (g.SensorId.Length > 0 && !g.SensorId.EndsWith("IDs") ? $" · SensorID {g.SensorId}" : g.SensorId.Length > 0 ? $" · {g.SensorId}" : "")
                + $" - {g.RowCount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} readings, {g.ExtremePeriods.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} extreme",
            ]));
            if (o.Series.Count > 1)
                B.P("The figures below are for all these sensors together; the chart shows each sensor in its own colour.", italic: true, size: 9.5);
        }
        if (o.SeriesChart is { } sc) B.Chart(sc);

        // 1 signals
        B.H1("1. Signals");
        if (sig.Count > 0)
            B.Table(["Priority", "Signal", "What was found"],
                    sig.Select(s => (IReadOnlyList<string?>)[S(s["priority"]), S(s["title"]), S(s["text"])]),
                    [0.9, 1.8, 3.8], firstColBold: true,
                    fill: (r, c) => c == 0 ? DocxBuilder.PriorityFill.GetValueOrDefault(S(sig[r]["priority"]).ToLowerInvariant(), "FFFFFF") : null);
        else
            B.P("No trend changes, stuck or missing data or early warnings were found.");

        // 2 monthly figures
        B.H1("2. Monthly figures");
        if (rows.Count > 0)
        {
            if (daily)
                B.Table(["Month", Head("Average", u), "Stuck h", "Missing h", "Extreme %"],
                        rows.Select(r => (IReadOnlyList<string?>)[S(r["month"]), Num(r["average"]), Num(r["stuck_hours"], 1), Num(r["missing_hours"], 1), Num(r["extreme_pct"], 1)]),
                        [1.3, 1.4, 1.2, 1.3, 1.3]);
            else
                B.Table(["Month", "Daytime", "Night", "Daily swing", "Swings / day", "Stuck h", "Missing h", "Extreme %", "Vs same time %"],
                        rows.Select(r => (IReadOnlyList<string?>)[S(r["month"]), Num(r["daytime"]), Num(r["night"]), Num(r["daily_swing"]),
                            Num(r["swings_per_day"], 1), Num(r["stuck_hours"], 1), Num(r["missing_hours"], 1), Num(r["extreme_pct"], 1), Num(r["same_time_flag_pct"], 1)]),
                        [0.85, 0.7, 0.65, 0.75, 0.75, 0.65, 0.75, 0.75, 0.75]);
            foreach (var ch in ReportCharts.Monthly(ins, u)) B.Chart(ch);
        }
        else B.P("Not enough data for monthly figures.");

        // 3 equipment health
        var rec = O(health, "recovery");
        var cyc = O(health, "cycles");
        var tests = Objs(health, "trend_tests").ToList();
        B.H1("3. Equipment health");
        if (Truthy(rec["available"]) || Truthy(cyc["available"]) || tests.Count > 0)
        {
            var kv = new List<IReadOnlyList<string?>>();
            if (Truthy(hs["available"]))
                kv.Add(["Health score", $"{G(hs["average_last_3"])}/100 over the last 3 months ({Str(hs["status"])}); {Str(hs["current_month"])}: {G(hs["current"])}"
                        + (Truthy(hs["main_cause"]) ? $"; main cause: {Str(hs["main_cause"])}" : "")
                        + (Truthy(hs["projection"]) ? $"; {Str(hs["projection"]!["text"])}" : "")]);
            if (Truthy(rec["available"]))
            {
                kv.Add(["Morning recovery time", $"median {Num(rec["median_min"], 0)} min; last 30 days {Num(rec["last_30_days_median_min"], 0)} min"
                        + (Truthy(rec["typical_start"]) ? $"; usually starts about {Str(rec["typical_start"])}" : "")]);
                kv.Add(["Recovery rate", $"median {Num(rec["median_rate_per_h"])}{u}/h; setback depth {Num(rec["median_depth"])}{u}"]);
                kv.Add(["Not recovered by noon", $"{Num(rec["not_recovered_pct"], 1)}% of {Str(rec["days"])} scheduled days; last 30 days {Num(rec["last_30_days_not_recovered_pct"], 1)}%"]);
                kv.Add(["Days", $"{(rec["heating_days"] is { } hd ? Str(hd) : "0")} warming up in the morning, {(rec["cooling_days"] is { } cd ? Str(cd) : "0")} cooling down"]);
            }
            else if (Truthy(rec["reason"])) kv.Add(["Morning recovery", Str(rec["reason"])]);
            if (Truthy(cyc["available"]))
                kv.Add(["Significant cycles per day", $"{Num(cyc["per_day_overall"], 1)} (moves of {Num(cyc["threshold"])}{u} or more)"]);
            if (kv.Count > 0) B.Kv(kv);
            var mrows = rows.Where(r => r["recovery_min"] is not null || r["cycles_per_day"] is not null).ToList();
            if (mrows.Count > 0)
            {
                B.H2("Monthly health figures");
                B.Table(["Month", "Health score", "Recovery min", u.Length > 0 ? $"Rate ({u}/h)" : "Rate per h", "Not recovered %", Head("Setback", u), "Cycles / day"],
                        mrows.Select(r => (IReadOnlyList<string?>)[S(r["month"]), Num(r["health_score"], 0), Num(r["recovery_min"], 0), Num(r["recovery_rate"]),
                            Num(r["not_recovered_pct"], 1), Num(r["setback_depth"]), Num(r["cycles_per_day"], 1)]),
                        [0.9, 0.9, 0.9, 0.9, 1.0, 0.9, 0.8]);
                if (Truthy(hs["available"]))
                    B.P("Health score: " + Str(hs["rule"]) + ". Status: " + S(hs["status_rule"]) + ".", size: 8.5, color: DocxBuilder.Muted, italic: true);
            }
            if (tests.Count > 0)
            {
                B.H2("Trend tests");
                B.Table(["Measure", "Trend", "Per month", "p", "Outlook"],
                        tests.Select(t => (IReadOnlyList<string?>)[Str(t["measure"]), Str(t["direction"]),
                            $"{Stats.SignedG(D(t["slope_per_month"]) ?? 0)} {S(t["unit"])}".Trim(), Stats.Fixed(D(t["p_value"]) ?? 0, 3, false),
                            Truthy(t["worsening"]) ? (t["projection"] is JsonObject pj && pj["text"] is { } tx ? Str(tx) : "-") : "-"]),
                        [1.9, 0.9, 1.0, 0.6, 2.1],
                        fill: (r, c) => c == 1 && Truthy(tests[r]["worsening"]) ? DocxBuilder.PriorityFill.GetValueOrDefault(S(tests[r]["priority"]).ToLowerInvariant(), "FFFFFF") : null);
                B.P("Mann-Kendall trend test (two-sided) and Theil-Sen slope on the full months; significant at p < 0.05. The outlook "
                    + "gives the month the trend line reaches 1.5 x (for a rate: 1/1.5 of) its level in the first 6 months. Monthly data "
                    + "has seasons, so compare a trend with the year-on-year figures.", size: 8.5, color: DocxBuilder.Muted, italic: true);
            }
        }
        else B.P(Truthy(health["reason"]) ? Str(health["reason"]) : "Equipment health needs readings during the day (hourly or more often) and at least 6 full months for the trend tests.");

        // 4 forecast
        B.H1("4. Next-day expected range and early warnings");
        if (Truthy(fc["available"]))
        {
            B.P(Forecasting.Describe(fc, u) + $" Early warning = {(Truthy(fc["run_rule"]) ? Str(fc["run_rule"]) : "several readings in a row outside the range")}.");
            var bm = Objs(bt, "monthly").ToList();
            if (bm.Count > 0)
            {
                B.H2("Accuracy month by month (tested on past days)");
                B.Table(["Month", Head("Forecast error", u), Head("Yesterday alone", u), "Better by"],
                        bm.Select(m => (IReadOnlyList<string?>)[Str(m["month"]), Num(m["blend_error"]), Num(m["yesterday_error"]),
                            Truthy(m["yesterday_error"]) ? Stats.Fixed(100 * (1 - D(m["blend_error"])!.Value / D(m["yesterday_error"])!.Value), 0, false) + "%" : "-"]),
                        [1.4, 1.6, 1.6, 1.2]);
            }
            var hz = Objs(fc, "horizon").ToList();
            if (hz.Count > 0)
            {
                B.H2("Accuracy by days ahead");
                B.Table(["Days ahead", Head("Typical error", u), Head("Range ±", u), "Range held"],
                        hz.Select(x => (IReadOnlyList<string?>)[Str(x["day"]), Num(x["typical_error"]), Num(x["range_plus_minus"]), $"{G(x["coverage_pct"])}%"]),
                        [1.2, 1.6, 1.6, 1.4]);
            }
            if (ReportCharts.ForecastErrors(fc, u) is { } fchart) B.Chart(fchart);
            var nxt = Objs(fc, "next").ToList();
            if (nxt.Count > 0)
            {
                B.H2("Expected values for the next day");
                int step = Math.Max(1, nxt.Count / 12);
                B.Table(["Time", Head("Expected", u), "Low", "High"],
                        nxt.Where((_, i) => i % step == 0).Select(n => (IReadOnlyList<string?>)[Str(n["time"]), Num(n["expected"]), Num(n["low"]), Num(n["high"])]),
                        [2.2, 1.4, 1.4, 1.4]);
            }
            var wk = Objs(fc, "week").ToList();
            if (wk.Count > 0)
            {
                B.H2("Next 7 days");
                B.Table(["Day", "From", Head("Average", u), "Low - high", Head("Range ±", u)],
                        wk.Select(w => (IReadOnlyList<string?>)[Str(w["day"]), Str(w["from"]), Num(w["average"]), $"{Num(w["low"])} - {Num(w["high"])}", Num(w["range_plus_minus"])]),
                        [0.6, 1.7, 1.2, 1.6, 1.2]);
            }
            B.H2("Early warnings (last 7 days)");
            B.P($"{Or0(fc["outside_range_last_7_days"])} of {Or0(fc["readings_last_7_days"])} readings were outside the range; "
                + $"{Or0(fc["warning_runs"])} run(s) of {Str(fc["min_run"])} or more readings in a row (early warnings).");
            var warns = Objs(fc, "warnings").ToList();
            if (warns.Count > 0)
                B.Table(["From", "Until", "Readings", Head("Largest difference", u)],
                        warns.Select(w => (IReadOnlyList<string?>)[S(w["time"]), S(w["until"]), S(w["readings"]),
                            $"{Num(w["difference"])} (value {Num(w["value"])}, expected {Num(w["expected"])})"]),
                        [1.5, 1.5, 0.9, 2.6]);
        }
        else B.P(Truthy(fc["reason"]) ? Str(fc["reason"]) : "No forecast for this data.");

        // 5 same time
        var st = O(ins, "same_time");
        B.H1("5. Compared with the same weekday and time");
        if (st["engine_extreme_pct"] is not null)
            B.P($"Compared with the same weekday and time over the previous 4 weeks, {Str(st["flag_pct"])}% of readings stand out "
                + $"(robust z of 3 or more), against {Str(st["engine_extreme_pct"])}% flagged Extreme by the analysis with the selected "
                + "baseline method. When the analysis flags many more, most of its flags come from the regular daily or weekly "
                + "schedule rather than from real problems - the Same weekday & time baseline avoids that.");
        else
            B.P("Not calculated for this data (needs several weeks of readings during the day).");

        // 6 questions
        if (qa.Count > 0)
        {
            B.H1("6. Questions and answers");
            B.P("Answers come from the calculated facts of this analysis only; numbers that are not in the facts are removed.",
                size: 9.5, color: DocxBuilder.Muted, italic: true);
            for (int i = 0; i < qa.Count; i++)
            {
                var x = qa[i];
                B.Paragraph([new DocxBuilder.Run($"Q{i + 1}. ", Bold: true), new DocxBuilder.Run(x.Question.Trim(), Bold: true)]);
                AnswerLines(B, x.Answer);
                B.P(x.Source == "openai" ? $"Answered by {(x.Model.Length > 0 ? x.Model : "OpenAI")}" : "Built-in answer", size: 8.5, color: DocxBuilder.Muted, italic: true);
            }
        }

        // notes
        B.H1("Notes");
        var d = O(ins, "definitions");
        B.P((daily ? "" : $"Daytime {(d["daytime"] is { } dt ? Str(dt) : "12:00-17:59")}, night {(d["night"] is { } nt ? Str(nt) : "23:00-06:59")}. ")
            + "Swings / day = changes of direction per day; stuck = unchanged value for 6 or more readings; missing = gaps longer "
            + "than 3 reading intervals; Vs same time % = readings that stand out against the same weekday and time over the "
            + "previous 4 weeks; recovery = minutes from 20% to 80% of the way from the night level (01:00-05:59) to the occupied "
            + "level (12:00-17:59); cycles = up/down moves of at least 3 typical steps. All figures are calculated from the data; "
            + "no machine-learning model is used.", size: 9, color: DocxBuilder.Muted);
        return B;
    }

    /// <summary>Lines of an answer: "- " lines become bullets (Python str.splitlines + strip).</summary>
    public static void AnswerLines(DocxBuilder B, string answer)
    {
        foreach (var raw in (answer ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("- ")) B.Bullet(line[2..]);
            else B.P(line);
        }
    }

    static string Or0(JsonNode? n) => Truthy(n) ? Str(n) : n is null ? "0" : Str(n);
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;
}
