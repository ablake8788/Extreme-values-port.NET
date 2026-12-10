using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TitaniumAnalytics.Core.Analysis;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Data;
using TitaniumAnalytics.Web.Services;

namespace TitaniumAnalytics.Web.Endpoints;

/// <summary>/api/history, /api/email, /api/ai-report/status and the routes that are not in the .NET version yet.</summary>
public static partial class OtherEndpoints
{
    [GeneratedRegex(@"[^A-Za-z0-9._ ()-]+")] private static partial Regex SafeName();

    public static void Map(WebApplication app)
    {
        // ------------------------------------------------------------------ history (SQL Server)
        var h = app.MapGroup("/api/history");
        h.MapGet("/status", (Settings s) =>
        {
            try { var hs = s.History; return Json.Ok(new Dictionary<string, object?> { ["enabled"] = hs.Enabled, ["auto_save"] = hs.AutoSave }); }
            catch (Exception ex) { return Json.Ok(new Dictionary<string, object?> { ["enabled"] = false, ["auto_save"] = false, ["error"] = ex.Message }); }
        });

        h.MapPost("/save-analysis", async (HttpContext ctx, Uploads uploads, Settings settings, HistoryWriter history) =>
        {
            var data = await Json.BodyAsync(ctx.Request);
            if (!history.IsEnabled) return Json.Error("The history database is switched off ([history] enabled = false).");
            var filters = data["filters"] as JsonObject;
            if (filters is not null && filters.Any(kv => kv.Value?.ToString() == DataLoader.All))
            {
                // "All sites": one run per site / sensor, each with its own analysis
                var path = uploads.Resolve(data["token"]?.ToString());
                if (path is null) return Json.Error("Unknown or expired upload. Please upload the file again.");
                var df = DataLoader.Read(path, data["sheet"]?.ToString());
                var fixedF = filters.Where(kv => kv.Value is not null && kv.Value.ToString() is not ("" or DataLoader.All))
                                    .ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
                var combos = DataLoader.GroupCombos(df).Select(c => c.values)
                                       .Where(c => fixedF.All(f => c.GetValueOrDefault(f.Key) == f.Value)).ToList();
                if (combos.Count > 1)
                {
                    var runs = new List<Dictionary<string, object?>>();
                    var errors = new List<string>();
                    foreach (var combo in combos)
                    {
                        var one = (JsonObject)data.DeepClone();
                        one["filters"] = new JsonObject(combo.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
                        var (hist, _) = await SaveOne(one, ctx, uploads, settings, history);
                        string label = string.Join(" - ", combo.Where(kv => DataLoader.PrimaryNames.Contains(Core.Util.Py.Norm(kv.Key)) || Core.Util.Py.Norm(kv.Key) == "sensorid").Select(kv => kv.Value));
                        if (label.Length == 0) label = string.Join(" - ", combo.Values);
                        if (hist.TryGetValue("run_id", out var id) && id is not null)
                            runs.Add(new() { ["run_id"] = id, ["status"] = hist.GetValueOrDefault("status"), ["label"] = label });
                        else errors.Add($"{label}: {hist.GetValueOrDefault("error") ?? "not saved"}");
                    }
                    if (runs.Count == 0) return Json.Error("Not saved: " + string.Join("; ", errors), 502);
                    return Json.Ok(new Dictionary<string, object?>
                    {
                        ["history"] = new Dictionary<string, object?>
                        {
                            ["run_id"] = runs[0]["run_id"], ["run_ids"] = runs.Select(r => r["run_id"]).ToList(), ["runs"] = runs,
                            ["status"] = runs[0]["status"], ["errors"] = errors,
                        },
                    });
                }
            }
            var (h1, status) = await SaveOne(data, ctx, uploads, settings, history);
            return status != 200 ? Results.Json(h1, Json.Options, statusCode: status) : Json.Ok(new Dictionary<string, object?> { ["history"] = h1 });
        });

        h.MapGet("/filters", async (HistoryReader reader) =>
        {
            try { return Json.Ok(await reader.FiltersAsync()); }
            catch (Exception ex) { return ReadError(ex); }
        });

        h.MapGet("/runs", async (string? period, string? from, string? to, string? site, string? sensor, string? sensor_id, HistoryReader reader) =>
        {
            try
            {
                var (a, b) = HistoryReader.PeriodRange(string.IsNullOrEmpty(period) ? "30d" : period, from, to);
                var runs = await reader.ListRunsAsync(a, b, site, sensor, sensor_id);
                return Json.Ok(new Dictionary<string, object?>
                {
                    ["runs"] = runs, ["from"] = a?.ToString("yyyy-MM-dd"), ["to"] = b?.ToString("yyyy-MM-dd"),
                    ["limit"] = HistoryReader.MaxRuns, ["truncated"] = runs.Count >= HistoryReader.MaxRuns,
                });
            }
            catch (Exception ex) { return ReadError(ex); }
        });

        h.MapGet("/runs/{runId:int}/periods", async (int runId, HistoryReader reader) =>
        {
            try { return Json.Ok(await reader.RunPeriodsAsync(runId)); }
            catch (Exception ex) { return ReadError(ex); }
        });

        // ------------------------------------------------------------------ email
        var e = app.MapGroup("/api/email");
        e.MapGet("/status", (EmailService mail) => Json.Ok(mail.PublicStatus()));
        e.MapPost("/send-file", async (HttpRequest r, EmailService mail) =>
        {
            if (!r.HasFormContentType) return Json.Error("No file was sent.");
            var form = await r.ReadFormAsync();
            var f = form.Files.GetFile("file");
            if (f is null) return Json.Error("No file was sent.");
            string name = SafeName().Replace(f.FileName ?? "file", "_").Trim(' ', '.');
            name = name.Length == 0 ? "file" : name.Length > 150 ? name[..150] : name;
            using var ms = new MemoryStream();
            await f.CopyToAsync(ms);
            try
            {
                string note = form["note"].ToString();
                return Json.Ok(await mail.SendAsync(name, ms.ToArray(), List(form["recipients"]), List(form["cc"]),
                                                    note.Length > 2000 ? note[..2000] : note));
            }
            catch (EmailException ex) { return Json.Error(ex.Message); }
        }).DisableAntiforgery();

        e.MapPost("/send", async (HttpRequest r, EmailService mail, ReportStore store) =>
        {
            var data = await Json.BodyAsync(r);
            var path = store.PathOf(data["token"]?.ToString());
            if (path is null) return Json.Error("This report is no longer available. Generate it again.", 404);
            static List<string> L(JsonNode? n) => n is JsonArray a ? a.Select(x => x?.ToString() ?? "").ToList() : List(n?.ToString());
            string note = data["note"]?.ToString() ?? "";
            try
            {
                return Json.Ok(await mail.SendAsync(ReportStore.DisplayName(path), File.ReadAllBytes(path), L(data["recipients"]), L(data["cc"]),
                                                    note.Length > 2000 ? note[..2000] : note));
            }
            catch (EmailException ex) { return Json.Error(ex.Message); }
        });

        // ------------------------------------------------------------------ AI report status
        app.MapGet("/api/ai-report/status", (Settings s, ReportStore store) =>
        {
            var st = s.Ai.PublicStatus(s.Mode);
            st["mode"] = s.Mode;
            st["can_open"] = store.CanOpen;
            st["formats"] = new[] { "docx", "xlsx", "both" };
            st["dotnet"] = true;
            return Json.Ok(st);
        });

        // ------------------------------------------------------------------ not ported yet
        foreach (var route in NotPorted)
            app.MapMethods(route.Path, [route.Method], () => Json.Error(
                $"{route.Feature} is not in the .NET version yet (see PORTING_STATUS.md). Use the Python app for it for now.", 501));
    }

    /// <summary>Routes of the Python app that the .NET version answers with 501 for now (listed in PORTING_STATUS.md).</summary>
    public static readonly (string Method, string Path, string Feature)[] NotPorted =
    [
        ("POST", "/api/chart3d", "3D chart"),
        ("POST", "/api/history/save-report", "Save a report to history"),
        ("POST", "/api/history/runs/{runId}/report", "History report"),
        ("POST", "/api/history/summary-chart", "History summary chart"),
        ("GET", "/api/source/status", "Live system (InfluxDB / ScyllaDB)"),
        ("GET", "/api/source/sites", "Live system (InfluxDB / ScyllaDB)"),
        ("GET", "/api/source/points", "Live system (InfluxDB / ScyllaDB)"),
        ("POST", "/api/source/load", "Live system (InfluxDB / ScyllaDB)"),
        ("GET", "/api/converter/settings", "File converter"),
        ("POST", "/api/converter/inspect", "File converter"),
        ("POST", "/api/converter/sheet", "File converter"),
        ("POST", "/api/converter/suggest", "File converter"),
        ("POST", "/api/converter/preview", "File converter"),
        ("POST", "/api/converter/convert", "File converter"),
        ("GET", "/api/converter/file/{token}", "File converter"),
        ("POST", "/api/converter/use", "File converter"),
    ];

    static List<string> List(string? value)
    {
        try { return JsonNode.Parse(string.IsNullOrEmpty(value) ? "[]" : value) is JsonArray a ? a.Select(x => x?.ToString() ?? "").ToList() : []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    static IResult ReadError(Exception ex) => ex is HistoryReadException or HistoryDbException
        ? Json.Error(ex.Message)
        : Json.Error("Could not read the history database: " + (ex.Message.Length > 300 ? ex.Message[..300] : ex.Message), 502);

    /// <summary>One run: (history, 200) or ({"error"}, status).</summary>
    static async Task<(Dictionary<string, object?> Hist, int Status)> SaveOne(JsonObject data, HttpContext ctx, Uploads uploads,
                                                                             Settings settings, HistoryWriter history)
    {
        var req = new AnalysisRequest(data);
        AnalysisRun run;
        try { run = ApiEndpoints.Analyze(req, uploads, settings); }
        catch (Exception ex) when (ApiEndpoints.Problem(ex) is { } msg) { return (new() { ["error"] = msg }, 400); }
        var hist = await history.SaveAnalysisAsync(run, req, ApiEndpoints.User(ctx), ApiEndpoints.Timezone(run), onDemand: true);
        if (hist is null || hist.ContainsKey("error"))
            return (new() { ["error"] = "Not saved: " + (hist?.GetValueOrDefault("error") ?? "history is off") }, 502);
        return (hist, 200);
    }
}
