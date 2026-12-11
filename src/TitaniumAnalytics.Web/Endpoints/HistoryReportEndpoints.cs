using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Analysis;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Data;
using TitaniumAnalytics.Reports;
using TitaniumAnalytics.Reports.Ooxml;
using TitaniumAnalytics.Web.Services;

namespace TitaniumAnalytics.Web.Endpoints;

/// <summary>
/// History tab: the report of a saved run (/api/history/runs/{id}/report), the summary chart of several runs
/// (/api/history/summary-chart) and "Save report to history" (/api/history/save-report).
/// Python: routes/history.py + history_reader.build_report / summary_chart.
/// </summary>
public static class HistoryReportEndpoints
{
    static readonly string[] RowColumns = ["Timestamp", "Value", "MovingAverage", "RollingStdDev", "UpperLimit", "LowerLimit", "ZScore",
                                           "ExtremeFlag", "ExtremeDirection", "State", "PersistenceCount", "ROC", "ROC_ZScore",
                                           "AbnormalChangeFlag", "MaterialChangeFlag", "MaterialityScore"];

    static IResult ReadError(Exception ex) => ex is HistoryReadException or HistoryDbException
        ? Json.Error(ex.Message)
        : Json.Error("Could not read the history database: " + (ex.Message.Length > 300 ? ex.Message[..300] : ex.Message), 502);

    static string Svg(ChartSpec chart) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(ChartSvg.Render(chart, standalone: true)));

    /// <summary>summary_from_table: the engine's summary counted again over the (possibly shorter) period.</summary>
    static AnalysisSummary SummaryFromTable(AnalysisTable t, JsonObject saved, ExtremeParams ext, int skipped, bool whole)
    {
        var z = t.ZScore.Where(v => !double.IsNaN(v)).Select(Math.Abs).ToList();
        var s = new AnalysisSummary
        {
            RowCount = t.Count, ReadingsInFile = t.Count + skipped,
            BaselineMethod = saved["baseline_method"]?.ToString() is { Length: > 0 } bm ? bm : ext.BaselineMethod,
            ExtremePeriods = t.ExtremeFlag.Count(f => f), PersistentPeriods = t.State.Count(x => x == "Persistent"),
            ConfirmedShiftPeriods = t.State.Count(x => x == "Confirmed/Materialized Shift"), MaterialExtremePeriods = t.MaterialExtremeFlag.Count(f => f),
            AbnormalChangePeriods = t.AbnormalChangeFlag.Count(f => f), MaterialChangePeriods = t.MaterialChangeFlag.Count(f => f),
            MaxGapMinutes = ext.MaxGapMinutes, SkippedReadings = skipped,
            MaxGapNote = whole ? saved["max_gap_note"]?.ToString() ?? "" : "",
            MaxAbsZScore = z.Count > 0 ? z.Max() : null,
        };
        if (whole && Pj.D(saved["readings_in_file"]) is { } rif && rif != 0) s.ReadingsInFile = (int)rif;
        if (saved["series"] is JsonArray { Count: 1 } ser && ser[0] is JsonObject one)
            s.Series = [new SeriesInfo { Group = one["group"]?.ToString() ?? "", SensorId = one["sensor_id"]?.ToString() ?? "", RowCount = s.RowCount, ExtremePeriods = s.ExtremePeriods }];
        return s;
    }

    /// <summary>_series_group: the series name as the analysis showed it (saved in the run's summary), else Site + SensorID.</summary>
    static SeriesInfo SeriesGroup(SavedRun run, int extreme)
    {
        var saved = run.Summary["series"] as JsonArray;
        var one = saved is { Count: 1 } && saved[0] is JsonObject o ? o : [];
        string sensorId = one["sensor_id"]?.ToString() is { Length: > 0 } sid ? sid : run.Info.GetValueOrDefault("SensorExternalId") as string ?? "";
        string group = one["group"]?.ToString() is { Length: > 0 } g ? g : run.Info.GetValueOrDefault("SiteName") as string ?? "";
        return new SeriesInfo { Group = group, SensorId = sensorId, RowCount = run.Table.Count, ExtremePeriods = extreme };
    }

    static (ExtremeParams, ChangeParams, MaterialityWeights) ParamsOf(SavedRun run, Settings settings)
    {
        var (ext, chg, w) = new AnalysisRequest(run.Parameters).Params(settings.Defaults);
        if (run.Info.GetValueOrDefault("MaxGapMinutes") is { } mg and not DBNull && run.Parameters["max_gap_minutes"] is null)
            ext = ext with { MaxGapMinutes = Convert.ToDouble(mg, System.Globalization.CultureInfo.InvariantCulture) };
        return (ext, chg, w);
    }

    static string Str(object? v) => v is null or DBNull ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";

    /// <summary>The readings for the interactive chart (as the Analysis tab sends them).</summary>
    static List<Dictionary<string, object?>> Rows(SavedRun run)
    {
        var t = run.Table;
        var all = ApiEndpoints.Rows(t);
        var rows = new List<Dictionary<string, object?>>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            var d = new Dictionary<string, object?>();
            foreach (var c in RowColumns) if (all[i].TryGetValue(c, out var v)) d[c] = v;
            d["Day/Night"] = run.DayNight[i];
            if (t.Reference is { } rf) d[rf.Label] = rf.Values[i];
            rows.Add(d);
        }
        return rows;
    }

    /// <summary>build_report: the statistical report of a saved run (rows, chart, markdown, Word + Excel files).</summary>
    public static Dictionary<string, object?> RunReport(SavedRun run, JsonObject data, int runId, int colorIndex, int skipped, bool whole, Settings settings, ReportStore store)
    {
        var (ext, chg, _) = ParamsOf(run, settings);
        var t = run.Table;
        var summary = SummaryFromTable(t, run.Summary, ext, skipped, whole);
        string valueColumn = Str(run.Info.GetValueOrDefault("ValueColumn")) is { Length: > 0 } vc ? vc : run.Parameters["value_column"]?.ToString() ?? "Value";
        var group = SeriesGroup(run, summary.ExtremePeriods);
        t.SeriesGroups = [group];
        string source = Str(run.Info.GetValueOrDefault("FileName"));
        string site = Str(run.Info.GetValueOrDefault("SiteName")), sensor = Str(run.Info.GetValueOrDefault("ChannelName"));
        var chart = ReportCharts.AnalysisChart(t, valueColumn, ext, colorOffset: colorIndex);
        string markdown = StatReport.Markdown(t, summary, ext, chg, valueColumn, source);
        string by = Str(run.Info.GetValueOrDefault("RunBy"));
        int cut = markdown.IndexOf("\n---\n", StringComparison.Ordinal);
        if (cut >= 0)
            markdown = markdown[..cut] + $"\n*Rebuilt from history run #{runId} (saved {HistoryReader.LocalTime(run.Info.GetValueOrDefault("RunAtUtc"))}" +
                       (by.Length > 0 ? $" by {by}" : "") + ").*\n\n---\n" + markdown[(cut + 5)..];
        var (first, last) = ReportEndpoints.Period(t);
        string period = ReportStore.PeriodTag(first, last);
        string fileBase = ReportStore.FileBase(site.Length > 0 && site != "Uploaded files" && group.SensorId.Length > 0 ? site : source.Length > 0 ? source : valueColumn);
        string baseName = $"{fileBase}_report_{period}";
        string location = data["location"]?.ToString()?.Trim() is { Length: > 0 } l ? (l.Length > 120 ? l[..120] : l)
            : string.Join(" - ", new[] { site, sensor }.Where(x => x.Length > 0)) is { Length: > 0 } ss ? ss : "Sensor";
        string units = data["units"]?.ToString()?.Trim() is { Length: > 0 } u ? (u.Length > 12 ? u[..12] : u) : Str(run.Info.GetValueOrDefault("UnitSymbol"));
        if (units.Length > 12) units = units[..12];
        string heading = $"{location} - Statistical report" + (units.Length > 0 ? $" ({units})" : "");
        var files = new List<(string Name, byte[] Blob, string Html)>();
        try
        {
            var B = StatReport.BuildDocx(markdown, chart, heading);
            files.Add((baseName + ".docx", B.ToBytes(), B.ToHtml(baseName + ".docx")));
            var X = StatReport.BuildXlsx(markdown, chart, t, true, heading);
            files.Add((baseName + ".xlsx", X.ToBytes(), X.ToHtml(baseName + ".xlsx")));
        }
        catch (Exception ex) { throw new HistoryReadException($"Could not build the report files: {ex.Message}"); }
        var facts = (JsonObject)Pj.ToNode(new Dictionary<string, object?>
        {
            ["period_start"] = first, ["period_end"] = last, ["location"] = location, ["units"] = units, ["report_type"] = "statistical",
            ["value_column"] = valueColumn, ["source_file"] = source, ["history_run_id"] = runId,
        })!;
        foreach (var (k, v) in System.Text.Json.JsonSerializer.SerializeToNode(summary)!.AsObject()) facts[k] = v?.DeepClone();
        var text = new JsonObject { ["content"] = null, ["source"] = "built-in", ["model"] = "", ["removed_sentences"] = new JsonArray(), ["note"] = $"Statistical report rebuilt from history run #{runId}" };
        var reports = files.Select(x =>
        {
            string token = store.Store(x.Blob, x.Name, x.Html);
            store.KeepSnapshot(token, facts, text, location, units, "all");
            return new Dictionary<string, object?> { ["token"] = token, ["filename"] = x.Name, ["size"] = x.Blob.Length, ["kind"] = Path.GetExtension(x.Name).TrimStart('.') };
        }).ToList();
        var details = new Dictionary<string, object?>();
        foreach (var k in new[] { "Customer", "Address", "NetworkId", "SensorLocation", "SensorCategory" })
            if (Str(run.Info.GetValueOrDefault(k)) is { Length: > 0 } dv) details[k] = dv;
        return new Dictionary<string, object?>
        {
            ["rows"] = Pj.Truthy(data["include_rows"]) ? Rows(run) : null,
            ["run"] = new Dictionary<string, object?>
            {
                ["id"] = runId, ["site"] = site, ["sensor"] = sensor, ["units"] = Str(run.Info.GetValueOrDefault("UnitSymbol")), ["file"] = source,
                ["value_column"] = valueColumn, ["sensor_id"] = group.SensorId, ["color"] = "#" + ReportCharts.SeriesColors[colorIndex % ReportCharts.SeriesColors.Length],
                ["run_at"] = HistoryReader.LocalTime(run.Info.GetValueOrDefault("RunAtUtc")), ["by"] = by.Length > 0 ? by : null,
                ["reference_column"] = t.Reference?.Label, ["details"] = details,
            },
            ["summary"] = summary, ["first"] = first, ["last"] = last,
            ["chart_svg_base64"] = Svg(chart with { WidthIn = 10, HeightIn = 4.6 }), ["chart_mime"] = "image/svg+xml",
            ["markdown"] = markdown, ["file_base"] = fileBase, ["period"] = period, ["base_name"] = baseName,
            ["reports"] = reports, ["can_open"] = store.CanOpen, ["folder"] = store.FolderForPage,
        };
    }

    public static void Map(WebApplication app)
    {
        var h = app.MapGroup("/api/history");

        h.MapPost("/runs/{runId:int}/report", async (int runId, HttpRequest r, Settings settings, HistoryReader reader, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            SavedRun run;
            DateOnly? start, end;
            int colorIndex = (int)(Pj.D(data["color_index"]) ?? 0);
            int skipped;
            try
            {
                start = HistoryReader.Day(data["start"]?.ToString()); end = HistoryReader.Day(data["end"]?.ToString());
                run = await reader.LoadRunAsync(runId, start, end);
                if (run.Table.Count < 2) return Json.Error("No saved readings in this period - choose another period.");
                bool whole0 = start is null && end is null;
                skipped = whole0 ? (int)(Pj.D(run.Summary["skipped_readings"]) ?? 0) : await reader.GapCountAsync(runId, start, end);
            }
            catch (Exception ex) { app.Logger.LogError(ex, "Reading run {RunId} failed", runId); return ReadError(ex); }
            try { return Json.Ok(RunReport(run, data, runId, colorIndex, skipped, start is null && end is null, settings, store)); }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "History report of run {RunId} failed", runId);
                return Json.Error($"Could not rebuild the report of run #{runId}: {ex.GetType().Name}: {ex.Message}", 500);
            }
        });

        h.MapPost("/summary-chart", async (HttpRequest r, Settings settings, HistoryReader reader) =>
        {
            var data = await Json.BodyAsync(r);
            List<int> ids;
            try { ids = (data["run_ids"] as JsonArray ?? []).Select(x => (int)(Pj.D(x) ?? throw new FormatException())).Distinct().Order().Take(ReportCharts.SeriesColors.Length).ToList(); }
            catch (Exception) { return Json.Error("run_ids must be run numbers."); }
            try
            {
                if (ids.Count < 2) return Json.Error("Tick at least two runs for a summary chart.");
                var start = HistoryReader.Day(data["start"]?.ToString()); var end = HistoryReader.Day(data["end"]?.ToString());
                var runs = new List<(SavedRun Run, SeriesInfo Group, int Index)>();
                ExtremeParams? ext = null;
                string valueColumn = "Value";
                for (int k = 0; k < ids.Count; k++)
                {
                    var run = await reader.LoadRunAsync(ids[k], start, end);
                    if (ext is null)
                    {
                        (ext, _, _) = ParamsOf(run, settings);
                        valueColumn = Str(run.Info.GetValueOrDefault("ValueColumn")) is { Length: > 0 } vc ? vc : run.Parameters["value_column"]?.ToString() ?? "Value";
                    }
                    if (run.Table.Count == 0) continue;
                    var g = SeriesGroup(run, run.Table.ExtremeFlag.Count(f => f));
                    if (g.Group.Length == 0) g.Group = $"Run #{ids[k]}";
                    runs.Add((run, g, k));
                }
                if (runs.Count < 2) return Json.Error("Only one of these runs has readings in this period - no summary chart.");
                var table = AnalysisTable.Concat(runs.Select(x => x.Run.Table).ToList());
                table.SeriesGroups = runs.Select(x => x.Group).ToList();
                if (runs.Any(x => x.Run.Table.Reference is not null))
                    table.Reference = new ReferenceSeries(runs.First(x => x.Run.Table.Reference is not null).Run.Table.Reference!.Label,
                        runs.SelectMany(x => x.Run.Table.Reference?.Values ?? Enumerable.Repeat<double?>(null, x.Run.Table.Count).ToList()).ToList());
                var chart = ReportCharts.AnalysisChart(table, valueColumn, ext!, 10, 4.6);
                var times = runs.SelectMany(x => x.Run.Table.Timestamp.Times ?? []).Where(x => x is not null).Select(x => x!.Value).ToList();
                var groupsJson = runs.Select(x => new Dictionary<string, object?>
                {
                    ["group"] = x.Group.Group, ["sensor_id"] = x.Group.SensorId, ["row_count"] = x.Group.RowCount, ["extreme_periods"] = x.Group.ExtremePeriods,
                    ["color"] = "#" + ReportCharts.SeriesColors[x.Index % ReportCharts.SeriesColors.Length], ["run_id"] = x.Run.RunId,
                }).ToList();
                var outD = new Dictionary<string, object?>
                {
                    ["chart_svg_base64"] = Svg(chart), ["chart_mime"] = "image/svg+xml", ["runs"] = groupsJson,
                    ["first"] = times.Count > 0 ? Py.TimestampStr(times.Min()) : "", ["last"] = times.Count > 0 ? Py.TimestampStr(times.Max()) : "",
                    ["value_column"] = valueColumn, ["rows"] = null, ["series"] = null,
                };
                if (Pj.Truthy(data["include_rows"]))
                {
                    var (rows, series) = CombinedRows(runs.Select(x => (x.Run, groupsJson[runs.IndexOf(x)])).ToList());
                    outD["rows"] = rows; outD["series"] = series;
                }
                return Json.Ok(outD);
            }
            catch (Exception ex) { app.Logger.LogError(ex, "History summary chart failed"); return ReadError(ex); }
        });

        // the last background saves to the history database (loading a run's readings), newest last
        // what SQL Server is doing for the history database (running / blocked requests, open transactions)
        h.MapGet("/diagnostics", async (HistoryReader reader, HistoryWriter history) =>
        {
            var d = await reader.DiagnosticsAsync();
            d["save_log"] = history.RecentLog();
            return Json.Ok(d);
        });
        h.MapGet("/save-log", (HistoryWriter history) => Json.Ok(new Dictionary<string, object?> { ["log"] = history.RecentLog() }));

        h.MapPost("/save-report", async (HttpRequest r, Settings settings, ReportStore store, HistoryWriter history) =>
        {
            var data = await Json.BodyAsync(r);
            var path = store.PathOf(data["token"]?.ToString());
            var snap = path is null ? null : ReportStore.Snapshot(path);
            if (path is null || snap is null) return Json.Error("This report is no longer available. Generate it again.", 404);
            if (snap["scope"]?.ToString() == "file")
                return Json.Error("A report made from a saved results file is not linked to an analysis, so it cannot be saved to the history.", 400);
            var ai = settings.Ai;
            var hist = await history.SaveReportsAsync(data["run_id"]?.ToString(), [(ReportStore.DisplayName(path), File.ReadAllBytes(path))],
                snap["facts"] as JsonObject ?? [], snap["text"] as JsonObject ?? [], snap["location"]?.ToString() ?? "", snap["units"]?.ToString() ?? "",
                snap["scope"]?.ToString() is { Length: > 0 } sc ? sc : "all", ai.ReferenceDocument, DocxText.Read(ai.ReferenceDocument), ApiEndpoints.User(r.HttpContext), onDemand: true);
            if (hist is null || hist.ContainsKey("error"))
                return Json.Error("Not saved: " + (hist?.GetValueOrDefault("error")?.ToString() ?? "history is off or no run"), 502);
            return Json.Ok(new Dictionary<string, object?> { ["history"] = hist });
        });
    }

    static readonly (string Key, string Col)[] SeriesCols =
        [("value", "Value"), ("ma", "MovingAverage"), ("up", "UpperLimit"), ("lo", "LowerLimit"), ("flag", "ExtremeFlag"), ("state", "State"), ("z", "ZScore")];

    /// <summary>_combined_rows: every run on one time line (a common grid at the runs' reading interval), one set of columns per run.</summary>
    static (List<Dictionary<string, object?>>, List<Dictionary<string, object?>>) CombinedRows(List<(SavedRun Run, Dictionary<string, object?> Group)> runs)
    {
        var steps = new List<double>();
        foreach (var (run, _) in runs)
        {
            var ts = (run.Table.Timestamp.Times ?? []).Where(t => t is not null).Select(t => t!.Value).Order().ToList();
            var d = ts.Zip(ts.Skip(1), (a, b) => (b - a).TotalMinutes).ToList();
            if (d.Count > 0) steps.Add(Py.Median(d));
        }
        int step = steps.Count > 0 ? Math.Max(1, (int)Py.RoundInt(steps.Min())) : 15;
        var labels = new List<string>();
        var grid = new SortedDictionary<DateTime, Dictionary<string, object?>>();
        var series = new List<Dictionary<string, object?>>();
        foreach (var (run, g) in runs)
        {
            string grp = g["group"]?.ToString() ?? "";
            string lab = labels.Contains(grp) ? $"{grp} #{g["run_id"]}" : grp;
            labels.Add(lab);
            var t = run.Table;
            var seen = new HashSet<DateTime>();
            for (int i = 0; i < t.Count; i++)
            {
                if (t.Timestamp.Times?[i] is not { } ti) continue;
                long ticks = TimeSpan.FromMinutes(step).Ticks;
                var key = new DateTime((long)Math.Round(ti.Ticks / (double)ticks, MidpointRounding.ToEven) * ticks);
                if (!seen.Add(key)) continue;
                if (!grid.TryGetValue(key, out var row)) grid[key] = row = new Dictionary<string, object?> { ["Timestamp"] = Py.TimestampStr(key) };
                row[$"Value ({lab})"] = double.IsNaN(t.Value[i]) ? null : t.Value[i];
                row[$"MovingAverage ({lab})"] = double.IsNaN(t.MovingAverage[i]) ? null : t.MovingAverage[i];
                row[$"UpperLimit ({lab})"] = double.IsNaN(t.UpperLimit[i]) ? null : t.UpperLimit[i];
                row[$"LowerLimit ({lab})"] = double.IsNaN(t.LowerLimit[i]) ? null : t.LowerLimit[i];
                row[$"ExtremeFlag ({lab})"] = t.ExtremeFlag[i];
                row[$"State ({lab})"] = t.State[i];
                row[$"ZScore ({lab})"] = double.IsFinite(t.ZScore[i]) ? t.ZScore[i] : null;
            }
            var s = new Dictionary<string, object?> { ["label"] = lab, ["sensor_id"] = g["sensor_id"] ?? "", ["color"] = g["color"], ["run_id"] = g["run_id"] };
            foreach (var (k, c) in SeriesCols) s[k] = $"{c} ({lab})";
            series.Add(s);
        }
        var rows = new List<Dictionary<string, object?>>(grid.Count);
        foreach (var (_, row) in grid)
        {
            bool any = false; string state = "Normal";
            for (int k = series.Count - 1; k >= 0; k--)          // the first run's state wins where several are extreme
                if (row.GetValueOrDefault((string)series[k]["flag"]!) is true) { any = true; state = row.GetValueOrDefault((string)series[k]["state"]!)?.ToString() ?? state; }
            foreach (var s in series)
                foreach (var (k, _) in SeriesCols) row.TryAdd((string)s[k]!, null);
            row["ExtremeFlag"] = any;
            row["State"] = state;
            rows.Add(row);
        }
        return (rows, series);
    }
}
