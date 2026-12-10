using System.Globalization;
using System.Text.Json.Nodes;
using TitaniumAnalytics.AI;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Reports.Ooxml;
using static TitaniumAnalytics.Reports.Pj;

namespace TitaniumAnalytics.Reports;

/// <summary>
/// report_docx.build_report: the Word "Results Analysis and Recommendations" report of the AI results report.
/// Tables come from the calculated facts; the wording from the AI (or the built-in text).
/// </summary>
public static class AiReportDocx
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string N0(JsonNode? n) => D(n) is { } d ? d.ToString("N0", Inv) : Str(n);
    static IEnumerable<string> Strings(JsonNode? n) => n is JsonArray a ? a.Select(x => S(x)) : n is null ? [] : [S(n)];

    /// <summary>same_units(ref_label, units): drawn on the value's own axis unless the unit plainly differs.</summary>
    public static bool SameUnits(string refLabel, string units)
    {
        string ru = refLabel.Contains('[') ? refLabel[(refLabel.LastIndexOf('[') + 1)..].TrimEnd(']').Trim().ToLowerInvariant() : "";
        string u = (units ?? "").Trim().ToLowerInvariant().Replace("°", "").Replace("deg", "");
        if (ru.Length == 0 || u.Length == 0) return true;
        return ru.Contains(u) || u.Contains(ru) || (ru.StartsWith('f') && u.StartsWith('f')) || (ru.StartsWith('c') && u.StartsWith('c'));
    }

    // ------------------------------------------------------------------ charts
    /// <summary>_chart_daily: typical value by hour of day (and the outside temperature by hour).</summary>
    public static ChartSpec DailyChart(JsonObject f, string units)
    {
        var hourly = Objs(O(f, "daily_cycle"), "hourly").ToList();
        var spec = new ChartSpec
        {
            Kind = ChartKind.TimeScatter, XIsDate = false, Title = "Typical daily cycle", ValueAxisTitle = units.Length > 0 ? units : "Value",
            WidthIn = 5.8, HeightIn = 2.4, XRange = (0, 23),
            Series = [new ChartSeries { Name = "Typical (median)", X = hourly.Select(h => D(h["hour"]) ?? 0).ToList(), Values = hourly.Select(h => D(h["typical"])).ToList(), Color = "2F6FED" }],
        };
        var o = O(f, "outside_temperature");
        var oh = Objs(o, "hourly").ToList();
        if (oh.Count > 0)
        {
            bool same = SameUnits(S(o["column"]), units);
            spec.Series.Add(new ChartSeries
            {
                Name = $"{S(o["column"])} (median)", X = oh.Select(h => D(h["hour"]) ?? 0).ToList(), Values = oh.Select(h => D(h["typical"])).ToList(),
                Color = ReportCharts.ReferenceColor, SecondaryAxis = !same,
            });
            if (!same) spec = spec with { SecondaryAxisTitle = S(o["column"]) };
        }
        return spec with
        {
            YRange = ReportCharts.NiceRange(spec.Series.Where(x => !x.SecondaryAxis).SelectMany(x => x.Values)),
            Y2Range = spec.Series.Any(x => x.SecondaryAxis) ? ReportCharts.NiceRange(spec.Series.Where(x => x.SecondaryAxis).SelectMany(x => x.Values)) : null,
        };
    }

    /// <summary>_chart_overview: the readings (broken at data gaps), the typical value for each hour, the outside
    /// temperature, and the readings inside an abnormality in orange.</summary>
    public static ChartSpec OverviewChart(ResultsFile rf, JsonObject f, string units)
    {
        var t = rf.Table;
        var idx = Enumerable.Range(0, t.Count).OrderBy(i => t.Timestamp.Times![i]!.Value).ToArray();   // prepare(): time order
        var times = idx.Select(i => t.Timestamp.Times![i]!.Value).ToArray();
        var prof = Objs(O(f, "daily_cycle"), "hourly").ToDictionary(h => (int)(D(h["hour"]) ?? 0), h => D(h["typical"]));
        double interval = D(f["interval_minutes"]) ?? 15;
        double breakMin = Math.Max(60, 4 * interval);
        var xs = new List<double>(); var ys = new List<double?>();
        for (int k = 0; k < idx.Length; k++)
        {
            if (k > 0 && (times[k] - times[k - 1]).TotalMinutes > breakMin) { xs.Add(times[k - 1].AddMinutes(1).ToOADate()); ys.Add(null); }
            xs.Add(times[k].ToOADate()); ys.Add(t.Value[idx[k]]);
        }
        var all = Enumerable.Range(0, xs.Count).ToList();
        var thin = ReportCharts.Thin(all, i => ys[i] ?? double.NaN, ReportCharts.MaxLinePoints);
        var spec = new ChartSpec
        {
            Kind = ChartKind.TimeScatter, Title = $"{S(f["location"])}: {Cut(S(f["period_start"]), 10)} to {Cut(S(f["period_end"]), 10)}",
            ValueAxisTitle = units.Length > 0 ? units : "Value", WidthIn = 6.2, HeightIn = 2.6, LegendPosition = "b",
            Series =
            [
                new ChartSeries { Name = "Measured", X = thin.Select(i => xs[i]).ToList(), Values = thin.Select(i => ys[i]).ToList(), Color = "2F6FED", LineWidthPt = 0.8 },
            ],
        };
        var typ = ReportCharts.Thin(Enumerable.Range(0, idx.Length).ToList(), k => prof.GetValueOrDefault(times[k].Hour) ?? double.NaN, ReportCharts.MaxLinePoints);
        spec.Series.Add(new ChartSeries
        {
            Name = "Typical for hour of day", X = typ.Select(k => times[k].ToOADate()).ToList(), Values = typ.Select(k => prof.GetValueOrDefault(times[k].Hour)).ToList(),
            Color = "8A96A3", LineWidthPt = 0.7, Dashed = true,
        });
        // outside temperature of each site / sensor, a few missing readings bridged
        if (rf.ReferenceColumn is { } refName)
        {
            bool same = SameUnits(refName, units);
            var groups = rf.Series.Count > 0 ? rf.Series.Select(s => (s.Label, Members: s.Members)).ToList() : [("", Enumerable.Range(0, rf.Rows.Length).ToArray())];
            for (int g = 0; g < groups.Count; g++)
            {
                var mem = groups[g].Members.OrderBy(k => rf.Times[k]).ToArray();
                var vals = mem.Select(k => rf.Num(refName, k)).ToArray();
                ReportCharts.InterpolateInside(vals, 0, vals.Length, 8);
                if (vals.Count(double.IsFinite) < 2) continue;
                var pick = ReportCharts.Thin(Enumerable.Range(0, mem.Length).ToList(), j => vals[j], ReportCharts.MaxLinePoints);
                spec.Series.Add(new ChartSeries
                {
                    Name = refName + (groups.Count > 1 && groups[g].Label.Length > 0 ? $" - {groups[g].Label.Split(" · ")[0]}" : ""),
                    X = pick.Select(j => rf.Times[mem[j]].ToOADate()).ToList(), Values = pick.Select(j => double.IsFinite(vals[j]) ? (double?)vals[j] : null).ToList(),
                    Color = ReportCharts.ReferenceColor, LineWidthPt = 1.0, Dashed = g % 2 == 1, SecondaryAxis = !same,
                });
            }
            if (!same) spec = spec with { SecondaryAxisTitle = refName };
        }
        // readings inside an abnormality
        var spans = Objs(f, "abnormalities").Select(a => (A: Parse(S(a["start"])), B: Parse(S(a["end"])))).Where(s => s.A is not null && s.B is not null).ToList();
        if (spans.Count > 0)
        {
            var inA = Enumerable.Range(0, idx.Length).Where(k => spans.Any(s => times[k] >= s.A && times[k] <= s.B.Value.AddSeconds(59))).ToList();
            if (inA.Count > 0)
                spec.Series.Add(new ChartSeries { Name = "Abnormality", X = inA.Select(k => times[k].ToOADate()).ToList(), Values = inA.Select(k => (double?)t.Value[idx[k]]).ToList(), Color = "F08C00", Markers = true });
        }
        // LibreOffice draws no lines when a later series is longer than the first one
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
            YRange = ReportCharts.NiceRange(spec.Series.Where(x => !x.SecondaryAxis).SelectMany(x => x.Values)),
            Y2Range = spec.Series.Any(x => x.SecondaryAxis) ? ReportCharts.NiceRange(spec.Series.Where(x => x.SecondaryAxis).SelectMany(x => x.Values)) : null,
            XRange = xr.Count > 0 ? (xr.Min(), xr.Max()) : null,
        };
    }

    static DateTime? Parse(string s) => Core.DateParser.TryParse(s, out var d) ? d : null;
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    // ------------------------------------------------------------------ sections
    static void TrendsSection(DocxBuilder B, JsonObject f, JsonObject c, string u)
    {
        var t = O(f, "trends");
        B.H1("5. Trends, forecast and early warnings");
        if (!Truthy(t["available"]))
        {
            B.P(Truthy(t["reason"]) ? S(t["reason"]) : "Trends were not calculated for this report.");
            return;
        }
        var bullets = Truthy(c["trends"]) ? Strings(c["trends"]).ToList() : Objs(t, "signals").Select(x => S(x["text"])).ToList();
        if (bullets.Count > 0) foreach (var b in bullets) B.Bullet(b);
        else B.P("No trend changes, stuck or missing data or early warnings were found.");
        var rows = Objs(t, "monthly").ToList();
        if (rows.Count > 0)
        {
            B.H2("Monthly figures");
            bool daily = Truthy(t["daily_data"]);
            if (daily)
                B.Table(["Month", u.Length > 0 ? $"Average ({u})" : "Average", "Stuck h", "Missing h", "Extreme %"],
                        rows.Select(r => (IReadOnlyList<string?>)[S(r["month"]), Num(r["average"]), Num(r["stuck_hours"], 1), Num(r["missing_hours"], 1), Num(r["extreme_pct"], 1)]),
                        [1.3, 1.4, 1.2, 1.3, 1.3]);
            else
                B.Table(["Month", "Daytime", "Night", "Daily swing", "Swings / day", "Stuck h", "Missing h", "Extreme %"],
                        rows.Select(r => (IReadOnlyList<string?>)[S(r["month"]), Num(r["daytime"]), Num(r["night"]), Num(r["daily_swing"]),
                            Num(r["swings_per_day"], 1), Num(r["stuck_hours"], 1), Num(r["missing_hours"], 1), Num(r["extreme_pct"], 1)]),
                        [0.95, 0.75, 0.7, 0.85, 0.85, 0.75, 0.85, 0.8]);
            var d = O(t, "definitions");
            B.P((daily ? "" : $"Daytime {Str(d["daytime"])}, night {Str(d["night"])}; ")
                + "swings / day = changes of direction per day; stuck = unchanged value for 6+ readings; "
                + "missing = gaps longer than 3 reading intervals.", size: 8.5, color: DocxBuilder.Muted, italic: true);
        }
        var fc = O(t, "forecast");
        if (Truthy(fc["available"]))
        {
            B.H2("Next-day expected range");
            B.P(Forecasting.Describe(fc, u) + $" Readings outside the range for {Str(fc["min_run"])} or more in a row are early warnings: " +
                $"{Str(fc["warning_runs"])} in the last 7 days.");
            var nxt = Objs(fc, "next").ToList();
            if (nxt.Count > 0)
            {
                int step = Math.Max(1, nxt.Count / 8);
                B.Table(["Time", u.Length > 0 ? $"Expected ({u})" : "Expected", "Low", "High"],
                        nxt.Where((_, i) => i % step == 0).Select(n => (IReadOnlyList<string?>)[S(n["time"]), Str(n["expected"]), Str(n["low"]), Str(n["high"])]),
                        [2.2, 1.4, 1.4, 1.4]);
            }
        }
        var rec = O(O(t, "health"), "recovery");
        var hs = O(O(t, "health"), "health_score");
        if (Truthy(rec["available"]) || Truthy(hs["available"])) B.H2("Equipment health");
        if (Truthy(hs["available"]))
            B.P($"Health score {G(hs["average_last_3"])}/100 over the last 3 months against the same months a year earlier ({Str(hs["status"])})"
                + (Truthy(hs["main_cause"]) ? $"; main cause: {Str(hs["main_cause"])}" : "")
                + (Truthy(hs["projection"]) ? $"; {Str(hs["projection"]!["text"])}" : "") + ".");
        if (Truthy(rec["available"]))
            B.P($"Morning recovery takes a median {Str(rec["median_min"])} min ({Str(rec["last_30_days_median_min"])} min in the last 30 days), " +
                $"at {Str(rec["median_rate_per_h"])}{u}/h; the space was not 80% of the way to its occupied level by noon on " +
                $"{Str(rec["not_recovered_pct"])}% of scheduled days. Worsening health trends are listed with the signals above.");
        var st = O(t, "same_time");
        if (st["engine_extreme_pct"] is not null)
            B.P($"Compared with the same weekday and time over the previous 4 weeks, {Str(st["flag_pct"])}% of readings stand out, " +
                $"against {Str(st["engine_extreme_pct"])}% flagged Extreme by the analysis with the selected baseline method.", size: 9.5);
    }

    static void OutsideSection(DocxBuilder B, JsonObject f, JsonObject c, string u)
    {
        if (f["outside_temperature"] is not JsonObject o || o.Count == 0) return;
        B.H1("5b. Outside temperature");
        var rows = new List<IReadOnlyList<string?>>
        {
            new[] { "Readings with outside temperature", $"{N0(o["readings_with_value"])} of {N0(o["readings_total"])} ({Str(o["coverage_pct"])}%)" },
            new[] { "Covered", $"{Str(o["first_reading"])} to {Str(o["last_reading"])}" },
            new[] { "Outside temperature", $"{Str(o["min"])}-{Str(o["max"])}{u}, average {Str(o["mean"])}{u}" },
        };
        if (o["gap_mean"] is not null)
        {
            rows.Add(["Gap (outside - value)", $"average {Str(o["gap_mean"])}{u}; largest {Str(o["gap_max"])}{u} ({Str(o["gap_max_time"])}); smallest {Str(o["gap_min"])}{u} ({Str(o["gap_min_time"])})"]);
            rows.Add(["Outside warmer than the value", $"{Str(o["outside_warmer_pct"])}% of the time"]);
        }
        if (o["gap_day"] is not null) rows.Add(["Gap by day / night", $"{Str(o["gap_day"])}{u} / {Str(o["gap_night"])}{u}"]);
        if (o["correlation_with_value"] is not null)
            rows.Add(["Value follows outside", $"{Str(o["relationship"])} (correlation {Str(o["correlation_with_value"])})"
                      + (o["value_change_per_degree_outside"] is not null ? $", {Str(o["value_change_per_degree_outside"])}{u} per degree" : "")]);
        if (o["extreme_pct_all"] is not null)
            rows.Add(["Extreme readings", $"{Str(o["extreme_pct_when_outside_hottest_quarter"])}% when hottest outside, " +
                                          $"{Str(o["extreme_pct_when_outside_coolest_quarter"])}% when coolest, {Str(o["extreme_pct_all"])}% overall"]);
        foreach (var p in Objs(o, "per_site"))
            rows.Add([$"Coverage: {Str(p["site"])}", $"{N0(p["readings_with_outside"])} of {N0(p["readings"])} readings ({Str(p["coverage_pct"])}%)"]);
        B.Kv(rows);
        foreach (var b in Strings(c["outside_temperature"])) B.Bullet(b);
    }

    // ------------------------------------------------------------------ the report
    public static DocxBuilder Build(ResultsFile rf, JsonObject f, ReportText text, string? referenceName, DateTime? now = null)
    {
        var c = text.Content;
        string u = S(f["units"]);
        var B = new DocxBuilder();
        string loc = S(f["location"]);
        string period = $"{Cut(S(f["period_start"]), 10)} to {Cut(S(f["period_end"]), 10)}";
        B.TitleBlock("Results Analysis and Recommendations", "", $"{loc}{(u.Length > 0 ? $" ({u})" : "")}  |  {period}", infoSize: 11);
        B.Footer($"Titanium Analytics  |  {loc}, {period}");

        B.H1("Summary");
        B.P("This report reviews an exported results file from the Extreme & Change Analytics Lab using three methods: " +
            "Extremes, Changes and Volatility. Each real abnormality is reported as location, condition, normal range, " +
            "observed value, magnitude, duration and status.");
        foreach (var s in Strings(c["summary_bullets"])) B.Bullet(s);
        var sIn = O(f, "settings_in_file");
        var dnc = O(f, "day_night_counts");
        B.Kv(
        [
            ["Source file", Truthy(f["source_name"]) ? S(f["source_name"]) : "Results of the current analysis"],
            ["Period", $"{S(f["period_start"])} to {S(f["period_end"])}"],
            ["Readings", $"{N0(f["readings"])}, about one every {Str(f["interval_minutes"])} minutes"
                         + (dnc.Count > 0 ? $" ({string.Join(", ", dnc.Select(kv => $"{N0(kv.Value)} {kv.Key}"))})" : "")],
            ["Analysis settings in the file", Truthy(sIn["window"]) ? $"Window {Str(sIn["window"])} (about {Str(sIn["window_hours"])} h), K_E {Str(sIn["k_e"])}" : "Not detected"],
            ["Reference", referenceName ?? "No reference document configured"],
        ]);

        B.H1("1. How this sensor normally behaves");
        B.P(S(c["normal_behavior"]));
        B.Table(["Hours", u.Length > 0 ? $"Typical value ({u})" : "Typical value"],
                Objs(O(f, "daily_cycle"), "blocks").Select(b => (IReadOnlyList<string?>)[S(b["hours"]),
                    Str(b["typical_min"]) != Str(b["typical_max"]) ? $"{Str(b["typical_min"])}-{Str(b["typical_max"])}" : Str(b["typical_min"])]),
                [2.2, 4.3]);
        B.Chart(DailyChart(f, u));
        B.Chart(OverviewChart(rf, f, u), "Orange dots: readings in an abnormality; the line breaks at data gaps. Dashed line: typical value for each hour of the day.");

        B.H1("2. Extremes: abnormalities found");
        B.P("Each reading was compared with the typical value for the same hour of the day. " +
            $"Deviations larger than {Str(f["deviation_threshold"])}{u} lasting at least an hour are reported.");
        int n = 0;
        var gaps = Objs(f, "data_gaps").ToList();
        foreach (var g in gaps)
        {
            n++;
            B.H2($"Abnormality {n}: Data gap");
            B.Kv([["Location", loc], ["Condition", "No readings received"], ["Normal", $"A reading about every {Str(f["interval_minutes"])} minutes"],
                  ["Observed", $"Last reading {S(g["start"])}, next reading {S(g["end"])}"], ["Magnitude", $"About {Str(g["missing_readings"])} readings missing"],
                  ["Duration", S(g["duration"])], ["Status", "Resolved, readings resumed"]]);
        }
        if (Truthy(c["gap_note"]) && gaps.Count > 0) B.P(S(c["gap_note"]));
        var notes = A(c, "abnormality_notes");
        var abn = Objs(f, "abnormalities").ToList();
        for (int i = 0; i < abn.Count; i++)
        {
            var a = abn[i];
            n++;
            var note = i < notes.Count && notes[i] is JsonObject jo ? jo : [];
            bool below = S(a["direction"]) == "below";
            string title = Truthy(note["title"]) ? S(note["title"]) : $"Unusually {(below ? "low" : "high")} value";
            B.H2($"Abnormality {n}: {title}");
            double? pk = D(a["peak_deviation"]);
            B.Kv([["Location", loc], ["Condition", $"Unusually {(below ? "low" : "high")} for the time of day"],
                  ["Normal range", $"{S(a["typical_range"])}{u}"],
                  ["Observed", $"{S(a["observed_range"])}{u}; {Str(a["observed"])}{u} at {S(a["peak_time"])}"],
                  ["Magnitude", $"Up to {(pk is { } p ? (IsInt(a["peak_deviation"]) ? Math.Abs((long)p).ToString(Inv) : Core.Util.Py.FloatRepr(Math.Abs(p))) : "None")}{u} {S(a["direction"])} typical"],
                  ["Duration", $"{S(a["duration"])} ({S(a["start"])} to {S(a["end"])}, {S(a["weekday"])})"],
                  ["Status", S(a["status"])]]);
            foreach (var b in Strings(note["context"])) B.Bullet(b);
            if (Truthy(note["hypothesis"])) B.P(S(note["hypothesis"]), boldLead: "Hypothesis to investigate (not a conclusion): ");
        }
        if (n == 0) B.P("No substantial abnormality was found against the typical daily cycle.");
        if (Truthy(c["minor_observations"]))
        {
            B.H2("Minor observations");
            foreach (var m in Strings(c["minor_observations"])) B.Bullet(m);
        }

        B.H1("3. Changes");
        foreach (var b in Strings(c["changes"])) B.Bullet(b);
        B.H1("4. Volatility");
        foreach (var b in Strings(c["volatility"])) B.Bullet(b);

        TrendsSection(B, f, c, u);
        OutsideSection(B, f, c, u);

        B.H1("6. Why the engine flagged what it did");
        var comp = Objs(f, "window_comparison").ToList();
        if (comp.Count > 0)
        {
            var head = new List<string> { "" };
            head.AddRange(comp.Select(r => $"Window {Str(r["window"])} (about {Str(r["hours"])} h)" + (Str(r["window"]) == Str(sIn["window"]) ? " - in file" : "")));
            var rows = new List<IReadOnlyList<string?>>
            {
                new[] { "Extreme readings" }.Concat(comp.Select(r => N0(r["extreme_readings"]))).ToList(),
                new[] { "Non-normal readings" }.Concat(comp.Select(r => N0(r["non_normal_readings"]))).ToList(),
                new[] { "Separate events" }.Concat(comp.Select(r => N0(r["events"]))).ToList(),
            };
            double w = 6.5 / (comp.Count + 1);
            B.Table(head, rows, Enumerable.Repeat(w, comp.Count + 1).ToList());
        }
        B.P(S(c["flags_explanation"]));

        B.H1("7. Recommendations");
        B.H2("Building operations");
        foreach (var r in A(c, "recommendations_operations").OfType<JsonObject>()) B.Numbered(S(r["title"]), S(r["text"]));
        B.H2("Analytics engine and app");
        int listId = B.NewNumberedList();
        foreach (var r in A(c, "recommendations_analytics").OfType<JsonObject>()) B.Numbered(S(r["title"]), S(r["text"]), listId);

        if (Truthy(c["market_review"]))
        {
            B.H1("8. Market review: results against the reference document");
            B.Table(["Promise in the document", "Today", "After the recommended fixes"],
                    A(c, "market_review").OfType<JsonObject>().Select(m => (IReadOnlyList<string?>)[S(m["promise"]), S(m["today"]), S(m["after"])]),
                    [2.1, 2.2, 2.2]);
            if (Truthy(c["market_note"])) B.P(S(c["market_note"]));
        }

        B.H1("Limitations");
        foreach (var b in Strings(c["limitations"])) B.Bullet(b);

        B.H1("About this report");
        var about = new List<string>
        {
            $"Generated {(now ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", Inv)} by the Extreme & Change Analytics Lab.",
            "All tables and numbers were computed by the app from the results data.",
        };
        if (text.Source == "openai")
        {
            about.Add($"Wording written by OpenAI ({text.Model}) from those facts and the reference document.");
            if (text.Removed.Count > 0) about.Add($"{text.Removed.Count} AI sentence(s) were removed because they contained numbers not found in the data.");
        }
        else about.Add(text.Note.Length > 0 ? text.Note : "Plain wording built by the app (AI not used).");
        foreach (var a in about) B.P(a, size: 9, color: DocxBuilder.Muted);
        return B;
    }

    static bool IsInt(JsonNode? n) => n is JsonValue v && (v.TryGetValue<int>(out _) || v.TryGetValue<long>(out _));
}
