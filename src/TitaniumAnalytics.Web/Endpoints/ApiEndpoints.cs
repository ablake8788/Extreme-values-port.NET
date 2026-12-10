using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using TitaniumAnalytics.AI;
using TitaniumAnalytics.Core.Analysis;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Facts;
using TitaniumAnalytics.Data;
using TitaniumAnalytics.Web.Services;

namespace TitaniumAnalytics.Web.Endpoints;

/// <summary>
/// /api routes of the analysis page (Python: routes/api.py). Same URLs, inputs and JSON as the Flask app.
/// </summary>
public static class ApiEndpoints
{
    static readonly string[] Allowed = [".csv", ".xlsx", ".xlsm"];

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/upload", async (HttpRequest req, Uploads uploads, Settings settings) =>
        {
            if (!req.HasFormContentType) return Json.Error("No file selected.");
            var form = await req.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || string.IsNullOrEmpty(file.FileName)) return Json.Error("No file selected.");
            string lower = file.FileName.ToLowerInvariant();
            if (!Allowed.Any(lower.EndsWith)) return Json.Error("Only .csv, .xlsx, or .xlsm files are supported.");
            if (file.Length > settings.Defaults.MaxUploadMb * 1024L * 1024L)
                return Json.Error($"The file is larger than the {settings.Defaults.MaxUploadMb} MB limit.", 413);
            string token = Guid.NewGuid().ToString("N");
            string ext = lower.EndsWith(".csv") ? ".csv" : ".xlsx";
            string path = Path.Combine(uploads.Folder, token + ext);
            await using (var fs = File.Create(path)) await file.CopyToAsync(fs);
            var (payload, status) = UploadPayload(path, file.FileName);
            return Results.Json(payload, Json.Options, statusCode: status);
        }).DisableAntiforgery();

        api.MapGet("/columns", (string? token, string? sheet, Uploads uploads) =>
        {
            var path = uploads.Resolve(token);
            if (path is null) return Json.Error("Unknown or expired upload. Please upload the file again.");
            try
            {
                var df = DataLoader.Read(path, sheet);
                return Json.Ok(new Dictionary<string, object?>
                {
                    ["columns"] = DataLoader.ColumnNames(df), ["groups"] = DataLoader.GroupValues(df), ["group_combos"] = DataLoader.GroupCombos(df),
                });
            }
            catch (DataLoadException ex) { return Json.Error(ex.Message); }
        });

        api.MapGet("/groups", (string? token, string? sheet, Uploads uploads) =>
        {
            var path = uploads.Resolve(token);
            if (path is null) return Json.Error("Unknown or expired upload. Please upload the file again.");
            try
            {
                var df = DataLoader.Read(path, sheet);
                return Json.Ok(new Dictionary<string, object?> { ["groups"] = DataLoader.GroupValues(df), ["group_combos"] = DataLoader.GroupCombos(df) });
            }
            catch (DataLoadException ex) { return Json.Error(ex.Message); }
        });

        api.MapGet("/time_range", (string? token, string? sheet, string? timestamp_column, string? filters, Uploads uploads) =>
        {
            var path = uploads.Resolve(token);
            if (path is null) return Json.Error("Unknown or expired upload. Please upload the file again.");
            try
            {
                Dictionary<string, string?>? f = null;
                try { f = JsonNode.Parse(filters ?? "null") is JsonObject o ? o.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString()) : null; }
                catch (JsonException) { f = null; }
                var df = DataLoader.Read(path, sheet);
                var (first, last, count) = DataLoader.TimeRange(df, string.IsNullOrEmpty(timestamp_column) ? null : timestamp_column, f);
                return Json.Ok(new Dictionary<string, object?>
                {
                    ["is_datetime"] = first is not null,
                    ["start"] = first?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    ["end"] = last?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    ["count"] = count,
                });
            }
            catch (DataLoadException ex) { return Json.Error(ex.Message); }
        });

        api.MapPost("/analyze", async (HttpContext ctx, Uploads uploads, Settings settings, ResultCache cache, HistoryWriter history) =>
        {
            var data = await Json.BodyAsync(ctx.Request);
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = Analyze(req, uploads, settings); }
            catch (Exception ex) when (Problem(ex) is { } msg) { return Json.Error(msg); }

            var hist = await SaveHistory(run, req, history, ctx);
            Dictionary<string, object?> outD;
            if (IsLarge(run, settings))
            {
                string rid = cache.Put(run);
                outD = ViewPayload(cache, rid, 0);
            }
            else
            {
                outD = new()
                {
                    ["summary"] = run.Result.Summary, ["rows"] = Rows(run.Result.Table), ["gaps"] = run.Gaps?.ToJson(),
                    ["removed_rows"] = run.RemovedRows.Select(r => Json.Safe(r)).ToList(),
                };
                AddListingColumns(outD, run.Series.Extras, run.Series.Categories);
            }
            if (hist is not null) outD["history"] = hist;
            return Json.Ok(outD);
        });

        api.MapPost("/analyze/view", async (HttpRequest r, ResultCache cache) =>
        {
            var data = await Json.BodyAsync(r);
            try
            {
                int k = data["series"] is { } s ? int.Parse(s.ToString(), CultureInfo.InvariantCulture) : 0;
                return Json.Ok(ViewPayload(cache, data["result_id"]?.ToString() ?? "", k));
            }
            catch (DataLoadException ex) { return Json.Error(ex.Message); }
            catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException) { return Json.Error(ex.Message); }
        });

        api.MapPost("/ask", async (HttpRequest r, Uploads uploads, Settings settings, IHttpClientFactory http) =>
        {
            var data = await Json.BodyAsync(r);
            string question = data["question"]?.ToString().Trim() ?? "";
            if (question.Length == 0) return Json.Error("Type a question first.");
            var req = new AnalysisRequest(data);
            AnalysisRun run;
            try { run = Analyze(req, uploads, settings); }
            catch (Exception ex) when (Problem(ex) is { } msg) { return Json.Error(msg); }
            string units = Cut(data["units"]?.ToString() ?? "", 12);
            string location = Cut(data["location"]?.ToString().Trim() ?? "", 120);
            if (location.Length == 0) location = req.ValueColumn;
            string filename = Uploads.OriginalName(run.FilePath, Path.GetFileName(run.FilePath));
            var facts = new JsonObject
            {
                ["location"] = location, ["units"] = units, ["source"] = filename,
                ["settings"] = new JsonObject { ["baseline_method"] = run.Ext.BaselineMethod, ["window"] = run.Ext.Window, ["k_e"] = run.Ext.KE },
                ["engine_summary"] = JsonSerializer.SerializeToNode(run.Result.Summary, Json.Options),
            };
            try
            {
                var f = ResultsFacts.Compute(run.Result.Table, null, location, units, filename);
                f.Remove("source_name");
                facts["facts"] = JsonSerializer.SerializeToNode(Json.Safe(f), Json.Options);
            }
            catch (Exception) { /* the trends below still answer most questions */ }
            try { facts["trends"] = TitaniumAnalytics.Core.Trends.TrendInsights.Compact(TitaniumAnalytics.Core.Trends.TrendInsights.Compute(run.Result.Table, units)); }
            catch (Exception) { facts["trends"] = new JsonObject { ["available"] = false }; }
            var ai = settings.Ai;
            IChatModel? model = ai.AiConfigured ? new OpenAiChatModel(http.CreateClient("openai"), ai) : null;
            return Json.Ok(await new AskAi(model).AskAsync(question, facts, r.HttpContext.RequestAborted));
        });

        api.MapPost("/reset", async (HttpRequest r, Uploads uploads) =>
        {
            var data = await Json.BodyAsync(r);
            var removed = new List<string>();
            var path = uploads.Resolve(data["token"]?.ToString());
            if (path is not null)
            {
                try { File.Delete(path); removed.Add(Path.GetFileName(path)); } catch (IOException) { }
                HistoryWriter.Forget(path);
            }
            return Json.Ok(new Dictionary<string, object?> { ["reset"] = true, ["removed"] = removed });
        });
    }

    // ------------------------------------------------------------------ helpers
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    /// <summary>The message shown for a bad request (Python: DataLoadError -> text, KeyError/ValueError/TypeError -> "Invalid parameters").</summary>
    public static string? Problem(Exception ex) => ex switch
    {
        DataLoadException d => d.Message,
        KeyError or FormatException or ArgumentException or InvalidCastException or OverflowException => $"Invalid parameters: {ex.Message}",
        _ => null,
    };

    public static AnalysisRun Analyze(AnalysisRequest req, Uploads uploads, Settings settings)
    {
        var path = uploads.Resolve(req.Token) ?? throw new DataLoadException("Unknown or expired upload. Please upload the file again.");
        return AnalysisPipeline.Run(path, req, settings.Defaults);
    }

    public static (Dictionary<string, object?> Payload, int Status) UploadPayload(string path, string filename)
    {
        List<string> sheets;
        Frame df;
        try
        {
            sheets = DataLoader.ListSheets(path);
            df = sheets.Count > 0 ? DataLoader.ReadSheet(path, sheets[0]) : DataLoader.ReadTable(path);
        }
        catch (DataLoadException ex)
        {
            try { File.Delete(path); } catch (IOException) { }
            return (new() { ["error"] = ex.Message }, 400);
        }
        var columns = DataLoader.ColumnNames(df);
        HistoryWriter.Remember(path, new() { ["type"] = "Upload", ["filename"] = filename, ["columns"] = columns });
        return (new()
        {
            ["token"] = Path.GetFileName(path), ["filename"] = filename, ["sheets"] = sheets, ["columns"] = columns,
            ["row_count"] = df.RowCount, ["groups"] = DataLoader.GroupValues(df), ["group_combos"] = DataLoader.GroupCombos(df),
        }, 200);
    }

    static bool IsLarge(AnalysisRun run, Settings settings)
    {
        int limit = settings.Defaults.LargeResultRows;
        var groups = run.Result.Summary.Groups ?? [];
        return limit > 0 && run.Result.Table.Count > limit && groups.Count > 1 && groups.Sum(g => g.RowCount) == run.Result.Table.Count;
    }

    /// <summary>The rows of a results table as JSON objects (Python: _fast_records), in the engine's column order.</summary>
    public static List<Dictionary<string, object?>> Rows(AnalysisTable t)
    {
        var rows = new List<Dictionary<string, object?>>(t.Count);
        for (int i = 0; i < t.Count; i++)
        {
            var d = new Dictionary<string, object?>(AnalysisTable.ColumnOrder.Length + 6);
            foreach (var c in AnalysisTable.ColumnOrder) d[c] = t.Cell(c, i);
            rows.Add(d);
        }
        return rows;
    }

    /// <summary>The file's Site / SensorID / Day/Night / outside temperature columns on every row (Python: _dl_add_category_columns).</summary>
    static void AddListingColumns(Dictionary<string, object?> outD, Dictionary<string, List<object?>> extras, List<string> categories)
    {
        if (outD["rows"] is not List<Dictionary<string, object?>> rows || rows.Count == 0 || extras.Count == 0) return;
        var cols = extras.Where(kv => kv.Value.Count == rows.Count).ToList();
        if (cols.Count == 0) return;
        for (int i = 0; i < rows.Count; i++)
            foreach (var (name, vals) in cols) rows[i][name] = vals[i];
        var cats = categories.ToHashSet();
        outD["category_columns"] = cols.Where(c => cats.Contains(c.Key)).Select(c => c.Key).ToList();
        outD["info_columns"] = cols.Where(c => !cats.Contains(c.Key)).Select(c => c.Key).ToList();
        outD["listing_columns"] = cols.Select(c => c.Key).ToList();
        var refCol = cols.Select(c => c.Key).FirstOrDefault(DataLoader.IsReferenceName);
        if (refCol is not null) outD["reference_column"] = refCol;
    }

    /// <summary>The /api/analyze answer for sensor k of a large result, plus "large" with every sensor's counts.</summary>
    static Dictionary<string, object?> ViewPayload(ResultCache cache, string rid, int k)
    {
        var entry = cache.Get(rid) ?? throw new DataLoadException("These results are no longer in memory. Please run the analysis again.");
        var (table, extras, summary, gaps, removed) = ResultCache.ViewParts(entry, k);
        var rows = Rows(table);
        foreach (var (name, vals) in extras)
            for (int i = 0; i < rows.Count && i < vals.Count; i++) rows[i][name] = vals[i];
        var cats = entry.Categories.ToHashSet();
        var overall = JsonSerializer.SerializeToNode(entry.Summary, Json.Options)!.AsObject();
        overall.Remove("groups");
        var sensors = ResultCache.Overview(entry);
        return new()
        {
            ["summary"] = summary, ["rows"] = rows, ["gaps"] = gaps?.ToJson(), ["removed_rows"] = removed.Select(r => Json.Safe(r)).ToList(),
            ["category_columns"] = extras.Keys.Where(cats.Contains).ToList(),
            ["info_columns"] = extras.Keys.Where(c => !cats.Contains(c)).ToList(),
            ["listing_columns"] = extras.Keys.ToList(),
            ["reference_column"] = extras.Keys.FirstOrDefault(DataLoader.IsReferenceName),
            ["large"] = new Dictionary<string, object?>
            {
                ["result_id"] = rid, ["index"] = k, ["count"] = sensors.Count, ["total_rows"] = entry.Table.Count,
                ["overall"] = overall, ["sensors"] = sensors,
            },
        };
    }

    public static string? User(HttpContext ctx) => ctx.User.Identity?.IsAuthenticated == true ? ctx.User.FindFirstValue(ClaimTypes.Name) : null;

    public static string? Timezone(AnalysisRun run)
    {
        var ctx = run.Series.Meta.Context;
        var tzCol = ctx.Keys.FirstOrDefault(c => c.Trim().ToLowerInvariant() is "timezone" or "time zone" or "tz");
        return tzCol is null ? null : ctx[tzCol].FirstOrDefault(v => v is not null && v.ToString() != "")?.ToString();
    }

    /// <summary>Report history (SQL Server) - only when [history] enabled = true; never breaks the analysis.</summary>
    static async Task<Dictionary<string, object?>?> SaveHistory(AnalysisRun run, AnalysisRequest req, HistoryWriter history, HttpContext ctx)
    {
        try { return await history.SaveAnalysisAsync(run, req, User(ctx), Timezone(run)); }
        catch (Exception ex) { return new() { ["error"] = Cut(ex.Message, 300) }; }
    }
}
