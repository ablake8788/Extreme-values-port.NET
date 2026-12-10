using System.Text.Json;
using System.Text.Json.Nodes;
using TitaniumAnalytics.AI;
using TitaniumAnalytics.Core.Config;
using TitaniumAnalytics.Data;

namespace TitaniumAnalytics.Web.Services;

/// <summary>
/// Where the app keeps its files and settings. The root folder holds config.ini / config.local.ini
/// (set APP_ROOT to use another folder); by default it is the folder the app runs from.
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }
    public string WebRoot { get; }
    public string StaticFolder => Path.Combine(WebRoot, "static");
    public string TemplatesFolder { get; }

    public AppPaths(IWebHostEnvironment env)
    {
        Root = Environment.GetEnvironmentVariable("APP_ROOT") is { Length: > 0 } r ? Path.GetFullPath(r) : FindRoot(env.ContentRootPath);
        WebRoot = env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot");
        TemplatesFolder = Path.Combine(env.ContentRootPath, "Templates");
    }

    /// <summary>The first folder upwards that has config.ini (so "dotnet run" in src\ finds the solution folder's settings).</summary>
    static string FindRoot(string start)
    {
        for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "config.ini"))) return d.FullName;
        return start;
    }
}

/// <summary>The settings, read again on each use so a changed config.local.ini needs no restart (as in Python).</summary>
public sealed class Settings(AppPaths paths)
{
    public IniSettings Ini => new(paths.Root);
    public AnalysisDefaults Defaults => AnalysisDefaults.From(Ini);
    public AiSettings Ai => AiSettings.Load(Ini);
    public HistorySettings History => HistorySettings.Load(Ini);
    public string Mode => Defaults.Mode;
    public bool IsServer => Mode == "server";
}

/// <summary>JSON the way the page expects it (property names as written, no NaN).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = null,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static IResult Ok(object? value) => Results.Json(value, Options);
    public static IResult Error(string message, int status = 400) => Results.Json(new Dictionary<string, object?> { ["error"] = message }, Options, statusCode: status);

    public static async Task<JsonObject> BodyAsync(HttpRequest req)
    {
        try { return await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>NaN / inf -> null all the way down (Python: _json_safe).</summary>
    public static object? Safe(object? o) => o switch
    {
        double d => double.IsFinite(d) ? d : null,
        float f => float.IsFinite(f) ? f : null,
        IDictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => Safe(kv.Value)),
        JsonNode n => n,
        string s => s,
        System.Collections.IEnumerable e => e.Cast<object?>().Select(Safe).ToList(),
        _ => o,
    };
}

/// <summary>Uploaded files: &lt;token&gt;.csv / .xlsx in the upload folder.</summary>
public sealed class Uploads(Settings settings)
{
    public string Folder
    {
        get
        {
            var f = settings.Defaults.UploadDir;
            Directory.CreateDirectory(f);
            return f;
        }
    }

    /// <summary>The upload's path, or null for an unknown / unsafe token (Python: _resolve_path).</summary>
    public string? Resolve(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        if (!token.All(c => char.IsAsciiLetterOrDigit(c) || c == '.') || token.Contains("..")) return null;
        var path = Path.Combine(Folder, token);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The upload's own file name (or the Live point), not the token.</summary>
    public static string OriginalName(string? path, string fallback)
    {
        if (path is null) return fallback;
        var meta = HistoryWriter.Recall(path);
        return meta.TryGetValue("filename", out var n) && n is not null && n.ToString().Length > 0 ? n.ToString() : fallback;
    }
}
