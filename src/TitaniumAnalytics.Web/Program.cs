using System.Globalization;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Data;
using TitaniumAnalytics.Web.Endpoints;
using TitaniumAnalytics.Web.Services;

// Titanium Analytics - Extreme & Change Analytics Lab (.NET 8 / ASP.NET Core)
//   /           the Angular app (wwwroot/ui, when built), else the original page
//   /classic    the original page (HTML / JS / CSS from the Python app, unchanged)
//   /api/...    the same routes and JSON as the Python (Flask) app
// Settings: config.ini + config.local.ini in the root folder (APP_ROOT), then environment variables.

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<AppPaths>();
builder.Services.AddSingleton<Settings>();
builder.Services.AddSingleton<Uploads>();
builder.Services.AddSingleton<ResultCache>();
builder.Services.AddSingleton<EmailService>();
builder.Services.AddSingleton<ReportStore>();
#if OFFLINE_BUILD
builder.Services.AddSingleton<IHistoryConnectionFactory, NoSqlServer>();
#else
builder.Services.AddSingleton<IHistoryConnectionFactory, SqlServerConnectionFactory>();
#endif
builder.Services.AddSingleton(sp =>
{
    var s = sp.GetRequiredService<Settings>();
    var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("history");
    return new HistoryWriter(() => s.History, sp.GetRequiredService<IHistoryConnectionFactory>(),
                             sp.GetRequiredService<AppPaths>().StaticFolder, m => log.LogWarning("{Message}", m));
});
builder.Services.AddSingleton(sp => new HistoryReader(() => sp.GetRequiredService<Settings>().History,
                                                      sp.GetRequiredService<IHistoryConnectionFactory>()));
builder.Services.AddHttpClient("openai");
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 512L * 1024 * 1024);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 512L * 1024 * 1024);

// settings that decide how the app starts
var startPaths = new AppPaths(builder.Environment);
var startIni = new TitaniumAnalytics.Core.Config.IniSettings(startPaths.Root);
var server = ServerSettings.Load(startIni);
Security.AddServices(builder, server);
if (Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is null && !args.Any(a => a.StartsWith("--urls")))
{
    var d = TitaniumAnalytics.Core.Config.AnalysisDefaults.From(startIni);
    builder.WebHost.UseUrls($"http://{d.Host}:{d.Port}");
}

var app = builder.Build();
var settings = app.Services.GetRequiredService<Settings>();
Security.Use(app, server, settings);

// the original page, with the [defaults] filled in (Python: render_template("index.html", defaults=Config))
app.MapGet("/classic", (HttpContext ctx, AppPaths paths) => Pages.Classic(ctx, paths, settings));
app.MapGet("/", (HttpContext ctx, AppPaths paths) =>
    File.Exists(Path.Combine(paths.WebRoot, "ui", "index.html")) ? Pages.Angular(ctx, paths) : Pages.Classic(ctx, paths, settings));
app.UseStaticFiles();
var ui = Path.Combine(startPaths.WebRoot, "ui");
if (Directory.Exists(ui))
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(ui) });

ApiEndpoints.Map(app);
ReportEndpoints.Map(app);
HistoryReportEndpoints.Map(app);
OtherEndpoints.Map(app);
app.MapGet("/api/defaults", () =>
{
    // the form defaults (not the folders or the address the app listens on)
    var d = System.Text.Json.JsonSerializer.SerializeToNode(settings.Defaults, Json.Options)!.AsObject();
    foreach (var k in new[] { "UploadDir", "Host", "Port" }) d.Remove(k);
    return Json.Ok(d);
});
app.MapGet("/api/app-info", (AppPaths paths) => Json.Ok(new Dictionary<string, object?>
{
    ["mode"] = settings.Mode, ["root"] = settings.IsServer ? null : paths.Root, ["runtime"] = Environment.Version.ToString(),
    ["config_files"] = settings.IsServer ? null : settings.Ini.FilesRead, ["not_ported"] = OtherEndpoints.NotPorted.Select(r => r.Path).Distinct(),
}));
// Angular routes (deep links) fall back to the Angular page
if (Directory.Exists(ui)) app.MapFallback((HttpContext ctx, AppPaths paths) =>
    ctx.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Pages.Angular(ctx, paths));

app.Run();

/// <summary>The HTML pages.</summary>
static class Pages
{
    public static IResult Classic(HttpContext ctx, AppPaths paths, Settings settings)
    {
        string html = File.ReadAllText(Path.Combine(paths.TemplatesFolder, "index.html"));
        var d = settings.Defaults;
        html = System.Text.RegularExpressions.Regex.Replace(html, @"\{\{\s*url_for\('static',\s*filename='([^']+)'\)\s*\}\}", m => "/static/" + m.Groups[1].Value);
        html = html.Replace("{{ '%g' % defaults.MAX_GAP_MINUTES }}", Py.FormatG(d.MAX_GAP_MINUTES));
        foreach (var p in typeof(TitaniumAnalytics.Core.Config.AnalysisDefaults).GetProperties())
        {
            object? v = p.GetValue(d);
            string text = v is double x ? Py.FloatRepr(x) : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
            html = html.Replace("{{ defaults." + p.Name + " }}", text);
        }
        html = html.Replace("</body>", Security.LogoutButton(ctx) + "</body>");
        return Results.Content(html, "text/html; charset=utf-8");
    }

    public static IResult Angular(HttpContext ctx, AppPaths paths) =>
        Results.Content(File.ReadAllText(Path.Combine(paths.WebRoot, "ui", "index.html"))
                            .Replace("</body>", Security.LogoutButton(ctx) + "</body>"), "text/html; charset=utf-8");
}

#if OFFLINE_BUILD
/// <summary>Offline builds have no SQL Server driver: the history database reports it is not available.</summary>
sealed class NoSqlServer : IHistoryConnectionFactory
{
    public System.Data.Common.DbConnection Create(HistorySettings settings) =>
        throw new HistoryDbException("This build has no SQL Server support (built with OfflineBuild=true).");
}
#endif

public partial class Program;
