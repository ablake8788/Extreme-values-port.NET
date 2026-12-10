using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using TitaniumAnalytics.Core.Config;

namespace TitaniumAnalytics.Web.Services;

/// <summary>
/// [server] settings (Python: server_settings.ServerSettings). mode = local: no login (this PC);
/// mode = server: a password is required for every page and /api call.
/// </summary>
public sealed record ServerSettings
{
    public string Mode { get; init; } = "local";
    public string Password { get; init; } = "";
    public string PasswordHash { get; init; } = "";
    public string SecretKey { get; init; } = "";
    public string Domain { get; init; } = "";
    public bool SecureCookies { get; init; }
    public double UploadMaxAgeHours { get; init; } = 24;
    public double SessionHours { get; init; } = 12;
    public int MaxLoginAttempts { get; init; } = 5;
    public int LockoutMinutes { get; init; } = 5;
    public string DefaultUser { get; init; } = "Artak";
    public bool IsServer => Mode == "server";

    public static ServerSettings Load(IniSettings ini)
    {
        string mode = ini.GetString("APP_MODE", "app", "mode", "local").ToLowerInvariant();
        if (mode is not ("local" or "server")) throw new InvalidOperationException($"Unknown mode '{mode}'. Use 'local' or 'server'.");
        string domain = ini.GetString("APP_DOMAIN", "server", "domain");
        return new ServerSettings
        {
            Mode = mode,
            Password = ini.GetString("APP_PASSWORD", "server", "password"),
            PasswordHash = ini.GetString("APP_PASSWORD_HASH", "server", "password_hash"),
            SecretKey = ini.GetString("APP_SECRET_KEY", "server", "secret_key"),
            Domain = domain,
            SecureCookies = ini.GetBool("APP_SECURE_COOKIES", "server", "secure_cookies", domain.Length > 0),
            UploadMaxAgeHours = ini.GetDouble("APP_UPLOAD_MAX_AGE_HOURS", "server", "upload_max_age_hours", 24),
            SessionHours = ini.GetDouble("APP_SESSION_HOURS", "server", "session_hours", 12),
            DefaultUser = ini.GetString("APP_DEFAULT_USER", "server", "default_user", "Artak"),
        };
    }

    /// <summary>Server mode never starts without a password and a secret key, so it is never online unprotected.</summary>
    public void Validate()
    {
        if (!IsServer) return;
        var problems = new List<string>();
        if (Password.Length == 0 && PasswordHash.Length == 0)
            problems.Add("a password (APP_PASSWORD, or [server] password in config.local.ini)");
        if (SecretKey.Length < 16)
            problems.Add("a secret key of at least 16 characters (APP_SECRET_KEY, or [server] secret_key in config.local.ini)");
        if (problems.Count > 0)
            throw new InvalidOperationException("Server mode is on but the app is missing " + string.Join(" and ", problems) +
                ". The app will not start without them, so it is never online unprotected. " +
                "Put them in config.local.ini or environment variables, or set [app] mode = local.");
    }

    /// <summary>
    /// The password: plain text compared in constant time, or a werkzeug hash "pbkdf2:sha256:N$salt$hex"
    /// (made by tools\set_password.py of the Python app).
    /// </summary>
    public bool PasswordOk(string given)
    {
        if (PasswordHash.Length > 0) return VerifyWerkzeug(PasswordHash, given);
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(Password));
    }

    static bool VerifyWerkzeug(string hash, string password)
    {
        var parts = hash.Split('$');
        if (parts.Length != 3) return false;
        var method = parts[0].Split(':');
        if (method.Length < 2 || method[0] != "pbkdf2") return false;     // scrypt hashes: use a plain password or a pbkdf2 hash
        var alg = method[1] switch { "sha256" => HashAlgorithmName.SHA256, "sha512" => HashAlgorithmName.SHA512, "sha1" => HashAlgorithmName.SHA1, _ => default };
        if (alg == default) return false;
        int iterations = method.Length > 2 && int.TryParse(method[2], out var it) ? it : 600000;
        byte[] expected;
        try { expected = Convert.FromHexString(parts[2]); } catch (FormatException) { return false; }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(parts[1]), iterations, alg, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>
/// Login and server protections for web deployment (Python: security.py), with ASP.NET Core cookie
/// authentication: login page, lockout after repeated wrong passwords, a signed time-limited form token,
/// secure cookies, security headers, removal of old uploads, and a "Log out" button on the page.
/// Does nothing in local mode.
/// </summary>
public static class Security
{
    public static readonly HashSet<string> OpenPaths = ["/login", "/login/check", "/logout", "/healthz"];
    static readonly ConcurrentDictionary<string, List<DateTime>> Failures = new();
    static DateTime _lastCleanup = DateTime.MinValue;
    const string LogoutSnippet =
        "<form method=\"post\" action=\"/logout\" class=\"tal-logout\" style=\"position:fixed;top:14px;right:16px;" +
        "z-index:60;margin:0\"><button type=\"submit\" style=\"height:32px;padding:0 14px;border-radius:6px;" +
        "border:1px solid rgba(255,255,255,.35);background:rgba(255,255,255,.08);color:#fff;font:600 13px " +
        "'Segoe UI',Arial,sans-serif;cursor:pointer\">Log out</button></form>";

    public static void AddServices(WebApplicationBuilder builder, ServerSettings s)
    {
        builder.Services.AddSingleton(s);
        if (!s.IsServer) return;
        builder.Services.AddDataProtection().SetApplicationName("titanium-analytics");
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = "tal_session";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = s.SecureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(s.SessionHours);
                o.SlidingExpiration = false;
                o.LoginPath = "/login";
                o.Events.OnRedirectToLogin = ctx =>
                {
                    if (ctx.Request.Path.StartsWithSegments("/api"))
                    {
                        ctx.Response.StatusCode = 401;
                        return ctx.Response.WriteAsJsonAsync(new Dictionary<string, string> { ["error"] = "Your session has ended. Please log in again." });
                    }
                    ctx.Response.Redirect("/login?next=" + Uri.EscapeDataString(SafeNext(ctx.Request.Path)));
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.All;
            o.KnownNetworks.Clear();
            o.KnownProxies.Clear();
        });
    }

    public static void Use(WebApplication app, ServerSettings s, Settings settings)
    {
        if (!s.IsServer) return;
        s.Validate();
        app.UseForwardedHeaders();
        app.UseAuthentication();
        app.Use(async (ctx, next) =>
        {
            CleanupUploads(settings, s);
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.XFrameOptions = "SAMEORIGIN";
            ctx.Response.Headers["Referrer-Policy"] = "same-origin";
            if (s.SecureCookies) ctx.Response.Headers.StrictTransportSecurity = "max-age=31536000";
            string path = ctx.Request.Path.Value ?? "/";
            if (OpenPaths.Contains(path) || ctx.User.Identity?.IsAuthenticated == true) { await next(); return; }
            if (path.StartsWith("/api/"))
            {
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new Dictionary<string, string> { ["error"] = "Your session has ended. Please log in again." });
                return;
            }
            ctx.Response.Redirect("/login?next=" + Uri.EscapeDataString(SafeNext(path)));
        });

        app.MapGet("/healthz", () => Results.Text("ok"));
        app.MapGet("/login", (HttpContext ctx, AppPaths paths, IDataProtectionProvider dp, string? next) =>
            ctx.User.Identity?.IsAuthenticated == true ? Results.Redirect(SafeNext(next)) : Render(paths, dp, SafeNext(next)));
        app.MapPost("/login", async (HttpContext ctx, AppPaths paths, IDataProtectionProvider dp) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            string next = SafeNext(form["next"]), typed = form["username"].ToString().Trim();
            string client = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            int wait = LockedFor(client, s);
            if (wait > 0) return Render(paths, dp, next, $"Too many attempts. Try again in {Math.Max(1, (int)Math.Round(wait / 60.0))} minute(s).", 401, user: typed);
            try { dp.CreateProtector("tal-login-form").ToTimeLimitedDataProtector().Unprotect(form["csrf"].ToString()); }
            catch (Exception) { return Render(paths, dp, next, "The form expired or was not valid. Please try again.", 401, user: typed); }
            if (s.PasswordOk(form["password"].ToString()))
            {
                Failures.TryRemove(client, out _);
                // the typed user name is not checked yet: the signed-in user is the default user (as in the Python app)
                var id = new ClaimsIdentity([new Claim(ClaimTypes.Name, s.DefaultUser)], CookieAuthenticationDefaults.AuthenticationScheme);
                await ctx.SignInAsync(new ClaimsPrincipal(id), new AuthenticationProperties { IsPersistent = true });
                return Results.Redirect("/login/check?next=" + Uri.EscapeDataString(next));
            }
            Failures.AddOrUpdate(client, _ => [DateTime.UtcNow], (_, l) => { lock (l) l.Add(DateTime.UtcNow); return l; });
            await Task.Delay(400);
            return Render(paths, dp, next, "That password is not correct.", 401, user: typed);
        }).DisableAntiforgery();
        app.MapGet("/login/check", (HttpContext ctx, AppPaths paths, IDataProtectionProvider dp, string? next) =>
        {
            if (ctx.User.Identity?.IsAuthenticated == true) return Results.Redirect(SafeNext(next));
            string detail = $"Diagnostics: address={ctx.Request.Scheme}://{ctx.Request.Host}/ scheme={ctx.Request.Scheme} " +
                            $"secure_cookies={s.SecureCookies} cookie_received={(ctx.Request.Cookies.Count > 0 ? "yes" : "no")}";
            return Render(paths, dp, SafeNext(next), "Your password was accepted, but your browser did not keep the sign-in. Open the site at https://" +
                          (s.Domain.Length > 0 ? s.Domain : ctx.Request.Host.ToString()) + " (with the padlock), allow cookies for it, and try again.", 401, detail);
        });
        app.MapMethods("/logout", ["GET", "POST"], async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync();
            return Results.Redirect("/login");
        }).DisableAntiforgery();
    }

    public static string LogoutButton(HttpContext ctx) =>
        ctx.User.Identity?.IsAuthenticated == true ? LogoutSnippet : "";

    static string SafeNext(string? path) =>
        string.IsNullOrEmpty(path) || !path.StartsWith('/') || path.StartsWith("//") || path.StartsWith("/login") ? "/" : path;

    static int LockedFor(string client, ServerSettings s)
    {
        if (!Failures.TryGetValue(client, out var list)) return 0;
        lock (list)
        {
            list.RemoveAll(t => (DateTime.UtcNow - t).TotalMinutes >= s.LockoutMinutes);
            if (list.Count < s.MaxLoginAttempts) return 0;
            return (int)(s.LockoutMinutes * 60 - (DateTime.UtcNow - list[0]).TotalSeconds) + 1;
        }
    }

    static IResult Render(AppPaths paths, IDataProtectionProvider dp, string next, string error = "", int status = 200, string detail = "", string user = "")
    {
        string token = dp.CreateProtector("tal-login-form").ToTimeLimitedDataProtector()
                         .Protect(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), TimeSpan.FromHours(2));
        string extra = error.Length > 0 ? $"<p class=\"err\" role=\"alert\">{WebUtility.HtmlEncode(error)}</p>" : "";
        if (detail.Length > 0) extra += $"<p class=\"detail\">{WebUtility.HtmlEncode(detail)}</p>";
        string html = File.ReadAllText(Path.Combine(paths.TemplatesFolder, "login.html"))
            .Replace("{{csrf}}", token).Replace("{{next}}", WebUtility.HtmlEncode(next))
            .Replace("{{user}}", WebUtility.HtmlEncode(user.Length > 0 ? (user.Length > 80 ? user[..80] : user) : "Artak"))
            .Replace("{{error}}", extra);
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    static void CleanupUploads(Settings settings, ServerSettings s)
    {
        if ((DateTime.UtcNow - _lastCleanup).TotalMinutes < 10) return;
        _lastCleanup = DateTime.UtcNow;
        try
        {
            var folder = settings.Defaults.UploadDir;
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder))
                if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours > s.UploadMaxAgeHours)
                    try { File.Delete(f); } catch (IOException) { }
        }
        catch (Exception) { }
    }
}
