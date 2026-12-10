using System.Net;
using System.Net.Mail;
using System.Text.RegularExpressions;
using TitaniumAnalytics.Core.Config;

namespace TitaniumAnalytics.Web.Services;

/// <summary>A message for the person using the app (no passwords, no server internals).</summary>
public sealed class EmailException(string message) : Exception(message);

public sealed record Recipient(string Name, string Address)
{
    public string Label() => Name.Length > 0 ? $"{Name} <{Address}>" : Address;
}

/// <summary>
/// Email buttons (Python: emailer.py). Files go only to the [email] to_email and cc_email addresses
/// (and typed addresses when allow_typed_recipients = true, optionally limited to allowed_domains).
/// Sent with System.Net.Mail: STARTTLS (port 587) or no encryption. Port 465 (implicit SSL) is not
/// supported by System.Net.Mail - use 587 with security = starttls.
/// </summary>
public sealed partial class EmailService(Settings settings, AppPaths paths)
{
    [GeneratedRegex(@"^[^@\s<>,;]+@[^@\s<>,;]+\.[^@\s<>,;]+$")] private static partial Regex AddrRx();

    public sealed record EmailSettings
    {
        public bool Enabled; public string Host = ""; public int Port = 587; public string Security = "starttls";
        public string Username = ""; public string Password = ""; public string FromAddress = ""; public string FromName = "Titanium Analytics";
        public List<Recipient> Recipients = []; public List<Recipient> Cc = []; public bool AllowTyped; public List<string> AllowedDomains = [];
        public int MaxTyped = 10; public string SubjectPrefix = "[Titanium Analytics]"; public double MaxAttachmentMb = 20; public double Timeout = 30;

        public bool Configured => Enabled && Host.Length > 0 && FromAddress.Length > 0 && Recipients.Count > 0;

        public string Problem()
        {
            if (!Enabled) return "Email is switched off - set [email] enabled = true in config.ini or config.local.ini.";
            var missing = new List<string>();
            if (Host.Length == 0) missing.Add("smtp_server");
            if (FromAddress.Length == 0) missing.Add("from_email");
            if (missing.Count > 0) return "Email is not set up - add " + string.Join(", ", missing) + " to [email] in config.local.ini.";
            if (Recipients.Count == 0) return "No recipients - add [email] to_email = address, address, ... to config.local.ini.";
            return "";
        }

        public List<Recipient> Allowed()
        {
            var seen = Recipients.Select(r => r.Address.ToLowerInvariant()).ToHashSet();
            return [.. Recipients, .. Cc.Where(r => !seen.Contains(r.Address.ToLowerInvariant()))];
        }

        public string TypedOk(string address)
        {
            if (!AllowTyped) return "Not on the recipients list in the settings";
            if (!AddrRx().IsMatch(address)) return "Not a valid email address";
            if (AllowedDomains.Count > 0 && !AllowedDomains.Contains(address.Split('@')[^1].ToLowerInvariant()))
                return "Only addresses at " + string.Join(", ", AllowedDomains) + " can be typed";
            return "";
        }
    }

    public static List<Recipient> ParseRecipients(string? text)
    {
        var outList = new List<Recipient>();
        if (string.IsNullOrWhiteSpace(text)) return outList;
        var seen = new HashSet<string>();
        foreach (var part in text.Replace(";", ",").Replace("\n", ",").Split(','))
        {
            string p = part.Trim();
            if (p.Length == 0) continue;
            string name = "", addr = p;
            int lt = p.IndexOf('<');
            if (lt >= 0 && p.EndsWith('>')) { name = p[..lt].Trim().Trim('"'); addr = p[(lt + 1)..^1].Trim(); }
            if (AddrRx().IsMatch(addr) && seen.Add(addr.ToLowerInvariant())) outList.Add(new Recipient(name, addr));
        }
        return outList;
    }

    public EmailSettings Load()
    {
        var ini = settings.Ini;
        string? G(string? env, params string[] keys)
        {
            foreach (var k in keys) if (ini.Get(env, "email", k) is { } v) return v;
            return env is null ? null : Environment.GetEnvironmentVariable(env);
        }
        int port = int.TryParse(G("APP_SMTP_PORT", "smtp_port"), out var p) ? p : 587;
        string sec = (G(null, "security") ?? (port == 465 ? "ssl" : "starttls")).Trim().ToLowerInvariant();
        return new EmailSettings
        {
            Enabled = IniSettings.Truthy(G("APP_EMAIL_ENABLED", "enabled"), false),
            Host = (G("APP_SMTP_HOST", "smtp_host", "smtp_server") ?? "").Trim(), Port = port, Security = sec,
            Username = (G("APP_SMTP_USER", "username", "smtp_user") ?? "").Trim(), Password = G("APP_SMTP_PASSWORD", "password", "smtp_password") ?? "",
            FromAddress = (G("APP_EMAIL_FROM", "from_address", "from_email") ?? "").Trim(), FromName = (G(null, "from_name") ?? "Titanium Analytics").Trim(),
            Recipients = ParseRecipients(G("APP_EMAIL_RECIPIENTS", "recipients", "to_email")),
            Cc = ParseRecipients(G("APP_EMAIL_CC", "cc", "cc_email", "cc_recipients")),
            SubjectPrefix = (G(null, "subject_prefix") ?? "[Titanium Analytics]").Trim(),
            MaxAttachmentMb = double.TryParse(G(null, "max_attachment_mb"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) ? m : 20,
            Timeout = double.TryParse(G(null, "timeout_seconds"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : 30,
            AllowTyped = IniSettings.Truthy(G("APP_EMAIL_ALLOW_TYPED", "allow_typed_recipients"), false),
            AllowedDomains = Regex.Split(G(null, "allowed_domains") ?? "", @"[,\s]+").Where(d => d.Trim().Length > 0)
                                  .Select(d => d.Trim().ToLowerInvariant().TrimStart('@')).ToList(),
        };
    }

    public Dictionary<string, object?> PublicStatus()
    {
        var s = Load();
        var ccs = s.Cc.Select(r => r.Address.ToLowerInvariant()).ToHashSet();
        return new()
        {
            ["configured"] = s.Configured, ["problem"] = s.Problem(),
            ["from"] = s.FromAddress.Length > 0 ? new MailAddress(s.FromAddress, s.FromName).ToString() : "",
            ["recipients"] = s.Allowed().Select(r => new Dictionary<string, object?>
            {
                ["name"] = r.Name, ["address"] = r.Address, ["default"] = ccs.Contains(r.Address.ToLowerInvariant()) ? "cc" : "to",
            }).ToList(),
            ["max_attachment_mb"] = s.MaxAttachmentMb, ["allow_typed"] = s.AllowTyped, ["allowed_domains"] = s.AllowedDomains,
        };
    }

    static List<Recipient> Pick(EmailSettings s, IEnumerable<string> wanted, bool required = true)
    {
        var allowed = s.Allowed().ToDictionary(r => r.Address.ToLowerInvariant());
        var outList = new List<Recipient>();
        var bad = new List<(string Why, string Addr)>();
        var seen = new HashSet<string>();
        foreach (var w in wanted)
        {
            string addr = w.Trim(), key = addr.ToLowerInvariant();
            if (!seen.Add(key)) continue;
            if (!allowed.TryGetValue(key, out var r))
            {
                string why = s.TypedOk(addr);
                if (why.Length > 0) { bad.Add((why, addr)); seen.Remove(key); continue; }
                r = new Recipient("", addr);
            }
            outList.Add(r);
        }
        if (bad.Count > 0) throw new EmailException(bad[0].Why + ": " + string.Join(", ", bad.Where(b => b.Why == bad[0].Why).Select(b => b.Addr)));
        if (required && outList.Count == 0) throw new EmailException("Choose at least one recipient.");
        return outList;
    }

    public async Task<Dictionary<string, object?>> SendAsync(string filename, byte[] data, IEnumerable<string> to, IEnumerable<string> cc, string note)
    {
        var s = Load();
        if (!s.Configured) throw new EmailException(s.Problem() is { Length: > 0 } pr ? pr : "Email is not set up.");
        if (s.Security == "ssl")
            throw new EmailException("[email] security = ssl (port 465) is not supported by the .NET app - use smtp_port = 587 with security = starttls.");
        var toList = Pick(s, to);
        var onTo = toList.Select(r => r.Address.ToLowerInvariant()).ToHashSet();
        var ccList = Pick(s, cc, required: false).Where(r => !onTo.Contains(r.Address.ToLowerInvariant())).ToList();
        var listed = s.Allowed().Select(r => r.Address.ToLowerInvariant()).ToHashSet();
        if (toList.Concat(ccList).Count(r => !listed.Contains(r.Address.ToLowerInvariant())) > s.MaxTyped)
            throw new EmailException($"At most {s.MaxTyped} typed addresses per email.");
        if (data.Length > s.MaxAttachmentMb * 1024 * 1024)
            throw new EmailException($"The file is {data.Length / 1048576.0:0.0} MB - more than the {s.MaxAttachmentMb:g} MB email limit. Download it and share it another way.");
        string subject = Path.GetFileNameWithoutExtension(filename).Replace("_", " ");
        using var msg = new MailMessage
        {
            From = new MailAddress(s.FromAddress, s.FromName),
            Subject = $"{s.SubjectPrefix} {subject}".Trim(),
            Body = $"Attached: {filename}\n\n" + (note.Trim().Length > 0 ? note.Trim() + "\n\n" : "") +
                   $"Sent from Titanium Analytics on {DateTime.Now:yyyy-MM-dd HH:mm}.",
        };
        foreach (var r in toList) msg.To.Add(new MailAddress(r.Address, r.Name));
        foreach (var r in ccList) msg.CC.Add(new MailAddress(r.Address, r.Name));
        msg.Attachments.Add(new Attachment(new MemoryStream(data), filename));
        string who = string.Join(", ", toList.Select(r => r.Address)) + (ccList.Count > 0 ? " cc " + string.Join(", ", ccList.Select(r => r.Address)) : "");
        using var client = new SmtpClient(s.Host, s.Port)
        {
            EnableSsl = s.Security == "starttls", Timeout = (int)(s.Timeout * 1000),
            Credentials = s.Username.Length > 0 ? new NetworkCredential(s.Username, s.Password) : null,
        };
        try { await client.SendMailAsync(msg); }
        catch (SmtpException ex) when (ex.StatusCode is SmtpStatusCode.MustIssueStartTlsFirst or SmtpStatusCode.ClientNotPermitted)
        {
            Log($"FAILED {filename} -> {who}: sign-in refused");
            throw new EmailException("The mail server refused the sign-in - check [email] smtp_user and smtp_password in config.local.ini.");
        }
        catch (Exception ex) when (ex is SmtpException or IOException)
        {
            Log($"FAILED {filename} -> {who}: {ex.GetType().Name}");
            throw new EmailException($"Could not send the email ({ex.GetType().Name}) - check [email] smtp_server, smtp_port and security, " +
                                     "and that this computer can reach the mail server.");
        }
        Log($"SENT {filename} ({data.Length:N0} bytes) -> {who}");
        return new()
        {
            ["sent"] = true, ["to"] = toList.Select(r => r.Label()).ToList(), ["cc"] = ccList.Select(r => r.Label()).ToList(),
            ["filename"] = filename, ["message_id"] = msg.Headers["Message-ID"],
        };
    }

    void Log(string line)
    {
        try
        {
            var d = Path.Combine(paths.Root, "logs");
            Directory.CreateDirectory(d);
            File.AppendAllText(Path.Combine(d, "email.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
        }
        catch (IOException) { }
    }
}
