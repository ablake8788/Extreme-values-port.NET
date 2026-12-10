using System.Text.Json;
using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Analysis;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Reports;
using TitaniumAnalytics.Data;
using TitaniumAnalytics.Web.Services;

namespace TitaniumAnalytics.Web.Endpoints;

/// <summary>
/// Reports: /api/insights, /api/insights-report (Trends, forecast and questions) and the routes every generated
/// report is served by - /api/ai-report/file|print|open|copy/{token} and /api/ai-report/open-folder.
/// </summary>
public static class ReportEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/insights", async (HttpRequest r, Uploads uploads, Settings settings) =>
        {
            var data = await Json.BodyAsync(r);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(new AnalysisRequest(data), uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            try { return Json.Ok(TrendInsights.Compute(run.Result.Table, Cut(Text(data["units"]), 12))); }
            catch (Exception ex) { return Json.Error($"Could not calculate the trends: {ex.Message}", 500); }
        });

        api.MapPost("/insights-report", async (HttpRequest r, Uploads uploads, Settings settings, AppPaths paths, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(req, uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            string valueColumn = req.ValueColumn;
            string location = Location(data, valueColumn);
            string units = Cut(Text(data["units"]).Trim(), 12);
            var qa = ReadQa(data, 30);
            JsonObject ins;
            byte[] blob;
            string html;
            var table = run.Result.Table;
            var (start, end) = Period(table);
            string name = $"{ReportStore.FileBase(Text(data["file_base"]) is { Length: > 0 } fb ? fb : filename)}_trends_{ReportStore.PeriodTag(start, end)}.docx";
            try
            {
                ins = TrendInsights.Compute(table, units);
                var series = run.Result.Summary.Series ?? [];
                ChartSpecOrNull(series.Count > 0, () => ReportCharts.AnalysisChart(table, valueColumn, run.Ext), out var seriesChart);
                var B = TrendsReport.Build(ins, new TrendsReport.Options
                {
                    Location = location, Units = units, SourceName = filename, ValueColumn = valueColumn,
                    BuildInfo = BuildInfo(paths), Qa = qa, Series = series, SeriesChart = seriesChart,
                });
                blob = B.ToBytes();
                html = B.ToHtml(name);
            }
            catch (Exception ex) { return Json.Error($"Could not build the trends report: {ex.Message}", 500); }
            string saved = store.SaveLocalCopy(name, blob);
            string token = store.Store(blob, name, html);
            return Json.Ok(new Dictionary<string, object?>
            {
                ["reports"] = new[] { store.Entry(token, name, blob, "docx", saved) },
                ["insights"] = ins, ["questions"] = qa.Count, ["can_open"] = store.CanOpen, ["folder"] = store.FolderForPage,
            });
        });

        // ------------------------------------------------------------------ Generate report & chart (statistical, no AI)
        api.MapPost("/report", async (HttpRequest r, Uploads uploads, Settings settings) =>
        {
            var data = await Json.BodyAsync(r);
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(req, uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            string valueColumn = data["value_column"] is null ? "Value" : req.ValueColumn;
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            string svg, markdown;
            try
            {
                svg = Reports.Ooxml.ChartSvg.Render(ReportCharts.AnalysisChart(run.Result.Table, valueColumn, run.Ext, 10, 4.6), standalone: true);
                markdown = StatReport.Markdown(run.Result.Table, run.Result.Summary, run.Ext, run.Chg, valueColumn, filename);
            }
            catch (Exception ex) { return Json.Error($"Could not generate report: {ex.Message}", 500); }
            var (start, end) = Period(run.Result.Table);
            string fileBase = ReportStore.FileBase(Text(data["file_base"]) is { Length: > 0 } fb ? fb : filename);
            string period = ReportStore.PeriodTag(start, end);
            return Json.Ok(new Dictionary<string, object?>
            {
                ["chart_svg_base64"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg)),
                ["chart_mime"] = "image/svg+xml",
                ["markdown"] = markdown,
                ["summary"] = run.Result.Summary,
                ["file_base"] = fileBase, ["period"] = period, ["base_name"] = $"{fileBase}_report_{period}",
            });
        });

        api.MapPost("/report/files", async (HttpRequest r, Uploads uploads, Settings settings, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            string fmt = (Text(data["format"]) is { Length: > 0 } f0 ? f0 : "both").Trim().ToLowerInvariant();
            if (fmt is not ("docx" or "xlsx" or "both")) return Json.Error("format must be docx, xlsx or both.");
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(req, uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            string valueColumn = data["value_column"] is null ? "Value" : req.ValueColumn;
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            string location = Location(data, valueColumn);
            string units = Cut(Text(data["units"]).Trim(), 12);
            bool includeData = data["include_data"] is null || Text(data["include_data"]).Trim().ToLowerInvariant() is not ("0" or "false" or "no");
            var table = run.Result.Table;
            var (start, end) = Period(table);
            string baseName = $"{ReportStore.FileBase(Text(data["file_base"]) is { Length: > 0 } fb ? fb : filename)}_report_{ReportStore.PeriodTag(start, end)}";
            string heading = $"{location} - Statistical report" + (units.Length > 0 ? $" ({units})" : "");
            var files = new List<(string Name, byte[] Blob, string Html)>();
            try
            {
                var chart = ReportCharts.AnalysisChart(table, valueColumn, run.Ext);
                var markdown = StatReport.Markdown(table, run.Result.Summary, run.Ext, run.Chg, valueColumn, filename);
                if (fmt is "docx" or "both")
                {
                    var B = StatReport.BuildDocx(markdown, chart, heading);
                    files.Add((baseName + ".docx", B.ToBytes(), B.ToHtml(baseName + ".docx")));
                }
                if (fmt is "xlsx" or "both")
                {
                    var X = StatReport.BuildXlsx(markdown, chart, table, includeData, heading);
                    files.Add((baseName + ".xlsx", X.ToBytes(), X.ToHtml(baseName + ".xlsx")));
                }
            }
            catch (Exception ex) { return Json.Error($"Could not build the report files: {ex.Message}", 500); }
            var reports = files.Select(x =>
            {
                string saved = store.SaveLocalCopy(x.Name, x.Blob);
                string token = store.Store(x.Blob, x.Name, x.Html);
                return store.Entry(token, x.Name, x.Blob, Path.GetExtension(x.Name).TrimStart('.'), saved);
            }).ToList();
            return Json.Ok(new Dictionary<string, object?>
            {
                ["reports"] = reports, ["base_name"] = baseName, ["can_open"] = store.CanOpen, ["folder"] = store.FolderForPage,
            });
        });

        // ------------------------------------------------------------------ Questions document ("Ask AI about this analysis")
        api.MapPost("/ask-report", async (HttpRequest r, Uploads uploads, Settings settings, AppPaths paths, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            var qa = ReadQa(data, 50);
            if (qa.Count == 0) return Json.Error("Ask a question first.");
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(req, uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            string valueColumn = data["value_column"] is null ? "Value" : req.ValueColumn;
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            var (start, end) = Period(run.Result.Table);
            string name = $"{ReportStore.FileBase(Text(data["file_base"]) is { Length: > 0 } fb ? fb : filename)}_questions_{ReportStore.PeriodTag(start, end)}.docx";
            byte[] blob; string html;
            try
            {
                var B = QaReport.Build(qa, Location(data, valueColumn), Cut(Text(data["units"]).Trim(), 12), filename, valueColumn, start, end,
                                       run.Result.Summary.Series ?? [], BuildInfo(paths));
                blob = B.ToBytes(); html = B.ToHtml(name);
            }
            catch (Exception ex) { return Json.Error($"Could not build the questions document: {ex.Message}", 500); }
            string token = store.Store(blob, name, html);
            return Json.Ok(new Dictionary<string, object?>
            {
                ["reports"] = new[] { new Dictionary<string, object?> { ["token"] = token, ["filename"] = name, ["size"] = blob.Length, ["kind"] = "docx" } },
                ["questions"] = qa.Count, ["can_open"] = store.CanOpen,
            });
        });

        // ------------------------------------------------------------------ Due diligence and application evaluation
        api.MapPost("/due-diligence", async (HttpRequest r, Uploads uploads, Settings settings, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(req, uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            string valueColumn = data["value_column"] is null ? "Value" : req.ValueColumn;
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            string location = Location(data, valueColumn);
            string units = Cut(Text(data["units"]).Trim(), 12);
            var (start, end) = Period(run.Result.Table);
            string name = $"{ReportStore.FileBase(Text(data["file_base"]) is { Length: > 0 } fb ? fb : filename)}_due_diligence_{ReportStore.PeriodTag(start, end)}.docx";
            byte[] blob; string html; DueDiligence.Summary summary;
            try
            {
                ChartSpecOrNull(true, () => ReportCharts.AnalysisChart(run.Result.Table, valueColumn, run.Ext), out var chart);
                var (B, sm) = DueDiligence.Build(run.Series.Timestamps, run.Series.Values, run.Result, run.Ext, run.Chg, run.Weights,
                                                 location, units, filename, valueColumn, chart);
                blob = B.ToBytes(); html = B.ToHtml(name); summary = sm;
            }
            catch (Exception ex) { return Json.Error($"Could not build the due diligence report: {ex.Message}", 500); }
            string saved = store.SaveLocalCopy(name, blob);
            string token = store.Store(blob, name, html);
            return Json.Ok(new Dictionary<string, object?>
            {
                ["reports"] = new[] { store.Entry(token, name, blob, "docx", saved) }, ["summary"] = summary.ToJson(),
                ["can_open"] = store.CanOpen, ["folder"] = store.FolderForPage,
            });
        });

        api.MapPost("/evaluation", async (HttpRequest r, Uploads uploads, Settings settings, AppPaths paths, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = ApiEndpoints.Analyze(req, uploads, settings); }
            catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return Json.Error(msg); }
            string valueColumn = data["value_column"] is null ? "Value" : req.ValueColumn;
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            string location = Location(data, valueColumn);
            string units = Cut(Text(data["units"]).Trim(), 12);
            var (start, end) = Period(run.Result.Table);
            string name = $"{ReportStore.FileBase(Text(data["file_base"]) is { Length: > 0 } fb ? fb : filename)}_evaluation_{ReportStore.PeriodTag(start, end)}.docx";
            byte[] blob; string html; Dictionary<string, object?> summary;
            try
            {
                var (B, sm) = AppEvaluation.Build(run.Series.Timestamps, run.Series.Values, run.Result, run.Ext, run.Chg, run.Weights,
                                                  location, units, filename, valueColumn, BuildInfo(paths));
                blob = B.ToBytes(); html = B.ToHtml(name); summary = sm;
            }
            catch (Exception ex) { return Json.Error($"Could not build the evaluation report: {ex.Message}", 500); }
            string saved = store.SaveLocalCopy(name, blob);
            string token = store.Store(blob, name, html);
            return Json.Ok(new Dictionary<string, object?>
            {
                ["reports"] = new[] { store.Entry(token, name, blob, "docx", saved) }, ["summary"] = summary,
                ["can_open"] = store.CanOpen, ["folder"] = store.FolderForPage,
            });
        });

        // ------------------------------------------------------------------ AI results report (Word and / or Excel)
        api.MapPost("/ai-report", async (HttpRequest r, Settings settings, ReportStore store, HistoryWriter history, IHttpClientFactory http) =>
        {
            if (!r.HasFormContentType) return Json.Error("No results file was sent.");
            var form = await r.ReadFormAsync();
            var up = form.Files["file"];
            if (up is null || string.IsNullOrEmpty(up.FileName)) return Json.Error("No results file was sent.");
            string F(string k) => form[k].ToString();
            string location = Cut(F("location").Trim(), 120);
            if (location.Length == 0) location = "Sensor";
            string units = Cut(F("units").Trim(), 12);
            string fileName = Path.GetFileName(up.FileName);
            var tmp = Path.Combine(Path.GetTempPath(), "tal_" + Guid.NewGuid().ToString("N") + Path.GetExtension(fileName).ToLowerInvariant());
            ResultsFile rf;
            JsonObject facts;
            try
            {
                await using (var fs = File.Create(tmp)) await up.CopyToAsync(fs);
                rf = ResultsFile.Read(tmp, fileName);
                var f = TitaniumAnalytics.Core.Facts.ResultsFacts.Compute(rf.Table, rf.DayNight, location, units, fileName);
                facts = (JsonObject)Pj.ToNode(f)!;
                try { facts["trends"] = TrendInsights.Compact(TrendInsights.Compute(rf.Table, units)); }
                catch (Exception ex) { facts["trends"] = new JsonObject { ["available"] = false, ["reason"] = $"Trends not calculated: {ex.GetType().Name}" }; }
            }
            catch (TitaniumAnalytics.Core.Facts.ResultsFacts.FactsException ex) { return Json.Error(ex.Message); }
            catch (Exception ex) { return Json.Error($"Could not read the results file: {ex.GetType().Name}"); }
            finally { try { File.Delete(tmp); } catch (IOException) { } }

            string fmt = (F("format") is { Length: > 0 } f1 ? f1 : "docx").Trim().ToLowerInvariant();
            if (fmt is not ("docx" or "xlsx" or "both")) return Json.Error("format must be docx, xlsx or both.");
            bool includeData = (F("include_data") is { Length: > 0 } inc ? inc : "1").Trim() is not ("0" or "false" or "no");

            var ai = settings.Ai;
            string refText = DocxText.Read(ai.ReferenceDocument);
            string? refName = ai.ReferenceDocument is { } rd && File.Exists(rd) ? Path.GetFileName(rd) : null;
            var model = ai.AiConfigured ? new TitaniumAnalytics.AI.OpenAiChatModel(http.CreateClient("openai"), ai) : null;
            var text = await new TitaniumAnalytics.AI.ReportAi(model).WriteReportTextAsync(facts, refText, r.HttpContext.RequestAborted);
            string sourceName = Cut(F("file_base").Trim(), 200);
            string period = ReportStore.PeriodTag(Pj.S(facts["period_start"]), Pj.S(facts["period_end"]));
            string baseName = sourceName.Length > 0 ? $"{ReportStore.FileBase(sourceName)}_AI_{period}"
                : $"{(System.Text.RegularExpressions.Regex.Replace(location, "[^A-Za-z0-9]+", "_").Trim('_') is var b0 && b0.Length > 0 ? Cut(b0, ReportStore.NameBaseMax).Trim('_') : "Sensor")}_{period}";

            var files = new List<(string Name, byte[] Data, string Html)>();
            if (fmt is "docx" or "both")
            {
                try
                {
                    var B = AiReportDocx.Build(rf, facts, text, refName);
                    files.Add((baseName + ".docx", B.ToBytes(), B.ToHtml(baseName + ".docx")));
                }
                catch (Exception ex) { return Json.Error($"Could not build the Word report: {ex.Message}", 500); }
            }
            if (fmt is "xlsx" or "both")
            {
                try
                {
                    var X = AiReportXlsx.Build(rf, facts, text, location, units, fileName, includeData);
                    files.Add((baseName + ".xlsx", X.ToBytes(), X.ToHtml(baseName + ".xlsx")));
                }
                catch (Exception ex)    // keep the Word report if only the Excel part fails
                {
                    app.Logger.LogError(ex, "Excel report failed");
                    if (files.Count == 0) return Json.Error($"Could not build the Excel report: {ex.Message}", 500);
                }
            }

            var textJson = new JsonObject
            {
                ["content"] = text.Content.DeepClone(), ["source"] = text.Source, ["model"] = text.Model,
                ["removed_sentences"] = new JsonArray(text.Removed.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()), ["note"] = text.Note,
            };
            string scope = F("scope") is { Length: > 0 } sc ? sc.Trim() : "all";
            Dictionary<string, object?>? hist = null;
            string runId = F("run_id").Trim();
            if (runId.Length > 0)
                hist = await history.SaveReportsAsync(runId, files.Select(x => (x.Name, x.Data)).ToList(), facts, textJson, location, units, scope,
                                                       ai.ReferenceDocument, refText, ApiEndpoints.User(r.HttpContext));
            var reports = files.Select(x =>
            {
                string saved = store.SaveLocalCopy(x.Name, x.Data);
                string token = store.Store(x.Data, x.Name, x.Html);
                store.KeepSnapshot(token, facts, textJson, location, units, scope);
                return store.Entry(token, x.Name, x.Data, Path.GetExtension(x.Name).TrimStart('.'), saved);
            }).ToList();
            string note = text.Note.Length > 0 ? text.Note : text.Removed.Count > 0 ? $"{text.Removed.Count} unverified sentence(s) removed" : "";
            var outD = new Dictionary<string, object?>(reports[0])
            {
                ["reports"] = reports, ["source"] = text.Source, ["note"] = note, ["can_open"] = store.CanOpen, ["folder"] = store.FolderForPage,
            };
            if (hist is not null) outD["history"] = hist;
            return Json.Ok(outD);
        }).DisableAntiforgery();

        // ------------------------------------------------------------------ the generated files
        var ar = app.MapGroup("/api/ai-report");
        ar.MapGet("/file/{token}", (string token, ReportStore store) =>
        {
            var path = store.PathOf(token);
            if (path is null) return Json.Error("This report is no longer available. Generate it again.", 404);
            return Results.File(File.ReadAllBytes(path), ReportStore.Mimes[Path.GetExtension(path).ToLowerInvariant()], ReportStore.DisplayName(path));
        });

        ar.MapGet("/print/{token}", (string token, ReportStore store, HttpResponse resp) =>
        {
            resp.Headers.CacheControl = "no-store";
            var path = store.PathOf(token);
            if (path is null) return Results.Content("<p>This report is no longer available - generate it again.</p>", "text/html", statusCode: 404);
            var page = ReportStore.PrintHtml(path);
            return page is null
                ? Results.Content("<p>This report has no printable page - open it in Word or Excel and print from there.</p>", "text/html", statusCode: 404)
                : Results.Content(page, "text/html; charset=utf-8");
        });

        ar.MapPost("/open/{token}", (string token, ReportStore store) =>
        {
            if (!store.CanOpen) return Json.Error("Open works in the PC version. Use Save as... or Download here.");
            var path = store.PathOf(token);
            if (path is null) return Json.Error("This report is no longer available. Generate it again.", 404);
            try
            {
                // Word / Excel show the file name, so open a copy with the readable name from the short temp folder
                var folder = Path.Combine(Path.GetTempPath(), "ExtremeAnalyticsLab");
                Directory.CreateDirectory(folder);
                var nice = Path.Combine(folder, ReportStore.FitName(folder, ReportStore.DisplayName(path)));
                File.Copy(path, nice, overwrite: true);
                ReportStore.ShellOpen(nice);
            }
            catch (Exception ex) { return Json.Error($"Could not open the report: {ex.Message}", 500); }
            return Json.Ok(new Dictionary<string, object?> { ["opened"] = true });
        });

        ar.MapPost("/copy/{token}", (string token, ReportStore store) =>
        {
            if (!store.IsLocal) return Json.Error("Saving to the reports folder works in the PC version. Use Save as... here.");
            if (string.IsNullOrEmpty(store.OutputFolder)) return Json.Error("No reports folder is set - add [reports] output_folder to config.ini.");
            var path = store.PathOf(token);
            if (path is null) return Json.Error("This report is no longer available. Generate it again.", 404);
            var saved = ReportStore.SaveCopy(store.OutputFolder, ReportStore.DisplayName(path), File.ReadAllBytes(path));
            if (saved.StartsWith("(not saved")) return Json.Error(saved.Trim('(', ')'), 500);
            return Json.Ok(new Dictionary<string, object?> { ["saved_to"] = saved });
        });

        ar.MapPost("/open-folder", (ReportStore store) =>
        {
            if (!store.CanOpen || string.IsNullOrEmpty(store.OutputFolder))
                return Json.Error("Opening the reports folder works in the PC version with [reports] output_folder set.");
            try
            {
                Directory.CreateDirectory(store.OutputFolder!);
                ReportStore.ShellOpen(store.OutputFolder!);
            }
            catch (Exception ex) { return Json.Error($"Could not open the folder: {ex.Message}", 500); }
            return Json.Ok(new Dictionary<string, object?> { ["opened"] = store.OutputFolder });
        });
    }

    // ------------------------------------------------------------------ helpers
    public static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    public static string Text(JsonNode? n) => n is null ? "" : n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : n.ToJsonString();

    /// <summary>location of the request, else the value column without its [unit], else "Sensor".</summary>
    public static string Location(JsonObject data, string valueColumn)
    {
        var loc = Cut(Text(data["location"]).Trim(), 120);
        if (loc.Length > 0) return loc;
        var v = valueColumn.Split('[')[0].Trim();
        return v.Length > 0 ? v : "Sensor";
    }

    /// <summary>qa [{question, answer, source, model}] of the request, cut like the Python app.</summary>
    public static List<QaItem> ReadQa(JsonObject data, int max)
    {
        var outList = new List<QaItem>();
        if (data["qa"] is not JsonArray arr) return outList;
        foreach (var x in arr.Take(max))
        {
            if (x is not JsonObject o) continue;
            var q = Text(o["question"]);
            if (q.Trim().Length == 0) continue;
            outList.Add(new QaItem(Cut(q, 1000), Cut(Text(o["answer"]), 8000), Cut(Text(o["source"]), 20), Cut(Text(o["model"]), 60)));
        }
        return outList;
    }

    /// <summary>First and last reading time as str(pd.Timestamp), or ("", "").</summary>
    public static (string Start, string End) Period(AnalysisTable t)
    {
        if (t.Timestamp.Times is not { } times) return ("", "");
        var ok = times.Where(x => x is not null).Select(x => x!.Value).ToList();
        return ok.Count == 0 ? ("", "") : (Py.TimestampStr(ok.Min()), Py.TimestampStr(ok.Max()));
    }

    /// <summary>"Build N" from static/build_info.json, as on the reports of the Python app.</summary>
    public static string BuildInfo(AppPaths paths)
    {
        try
        {
            var n = JsonNode.Parse(File.ReadAllText(Path.Combine(paths.StaticFolder, "build_info.json")).TrimStart('﻿'));
            return $"Build {n?["build"]?.ToString() ?? "None"}";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>A chart that must not stop the report: null when it cannot be drawn.</summary>
    static void ChartSpecOrNull(bool wanted, Func<Reports.Ooxml.ChartSpec> make, out Reports.Ooxml.ChartSpec? chart)
    {
        chart = null;
        if (!wanted) return;
        try { chart = make(); } catch (Exception) { chart = null; }
    }
}
