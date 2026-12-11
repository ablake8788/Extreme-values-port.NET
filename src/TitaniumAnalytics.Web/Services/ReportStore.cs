using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TitaniumAnalytics.Web.Services;

/// <summary>
/// Generated reports, kept for Open / Save as / Download / Print (Python: ai_report._store and friends).
/// Each one is uploads/reports/&lt;16 hex&gt;.docx|.xlsx, with its download name in &lt;token&gt;.name and its
/// printable page in &lt;token&gt;.print.html. Kept KeepHours hours.
/// </summary>
public sealed partial class ReportStore(Settings settings)
{
    public const int KeepHours = 24;
    public const int NameBaseMax = 24;
    public const int PathMax = 250;
    public static readonly Dictionary<string, string> Mimes = new()
    {
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
    };

    [GeneratedRegex("^[0-9a-f]{16}$")] private static partial Regex TokenRx();
    [GeneratedRegex(@"\.[A-Za-z0-9]{2,5}$")] private static partial Regex ExtRx();
    [GeneratedRegex(@"\s+\d{4}-\d{2}-\d{2}\s+to\s+\d{4}-\d{2}-\d{2}(\s*\(live\))?$", RegexOptions.IgnoreCase)] private static partial Regex LiveTailRx();
    [GeneratedRegex(@"_(AI|report|results|chart|extreme_listing|extreme_data|extreme_chart|due_diligence|evaluation|trends)(_[A-Za-z0-9]+)*_\d{8}-\d{8}$", RegexOptions.IgnoreCase)] private static partial Regex KindTailRx();
    [GeneratedRegex("[^A-Za-z0-9]+")] private static partial Regex NonAlnumRx();
    [GeneratedRegex(@"\d{8}-\d{8}$")] private static partial Regex DatesTailRx();

    public bool IsLocal => settings.Mode == "local";
    /// <summary>Open in Word / Excel and Open folder work in the PC version on Windows.</summary>
    public bool CanOpen => IsLocal && OperatingSystem.IsWindows();
    public string? OutputFolder => settings.Ai.OutputFolder;

    public string Folder
    {
        get
        {
            var d = Path.Combine(settings.Defaults.UploadDir, "reports");
            Directory.CreateDirectory(d);
            var cutoff = DateTime.UtcNow.AddHours(-KeepHours);
            foreach (var f in Directory.EnumerateFiles(d))
            {
                try { if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return d;
        }
    }

    public string Store(byte[] data, string name, string? printHtml = null)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var d = Folder;
        File.WriteAllBytes(Path.Combine(d, token + Path.GetExtension(name).ToLowerInvariant()), data);
        File.WriteAllText(Path.Combine(d, token + ".name"), name, new UTF8Encoding(false));
        if (printHtml is not null) File.WriteAllText(Path.Combine(d, token + ".print.html"), printHtml, new UTF8Encoding(false));
        return token;
    }

    public string? PathOf(string? token)
    {
        if (token is null || !TokenRx().IsMatch(token)) return null;
        var d = Folder;
        foreach (var ext in Mimes.Keys)
        {
            var p = Path.Combine(d, token + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static string DisplayName(string path)
    {
        try
        {
            var n = File.ReadAllText(Path.ChangeExtension(path, ".name")).Trim();
            return n.Length > 0 ? n : Path.GetFileName(path);
        }
        catch (IOException) { return Path.GetFileName(path); }
    }

    public static string? PrintHtml(string path)
    {
        var p = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".print.html");
        return File.Exists(p) ? File.ReadAllText(p) : null;
    }

    /// <summary>file_base: the source file name without extension and export tail, at most NameBaseMax characters, cut after a whole word.</summary>
    public static string FileBase(string? name, int limit = NameBaseMax)
    {
        var stem = ExtRx().Replace((name ?? "").Trim(), "");
        stem = LiveTailRx().Replace(stem, "");
        stem = NonAlnumRx().Replace(stem, "_").Trim('_');
        stem = KindTailRx().Replace(stem, "");
        if (stem.Length > limit)
        {
            var cut = stem[..limit];
            if (stem[limit] != '_' && cut.Contains('_')) cut = cut[..cut.LastIndexOf('_')];
            stem = cut;
        }
        stem = stem.Trim('_');
        return stem.Length > 0 ? stem : "data";
    }

    /// <summary>period_tag: YYYYMMDD-YYYYMMDD from the first 10 characters of the start and end.</summary>
    public static string PeriodTag(string? start, string? end)
    {
        static string T(string? s)
        {
            var x = (s ?? "");
            x = (x.Length > 10 ? x[..10] : x).Replace("-", "");
            return x.Length > 0 ? x : "00000000";
        }
        return $"{T(start)}-{T(end)}";
    }

    /// <summary>fit_name: shortens the name (keeping the dates and extension) so folder + name stays under PathMax.</summary>
    public static string FitName(string? folder, string name)
    {
        int room = folder is { Length: > 0 } ? PathMax - folder.Length - 1 : PathMax;
        if (name.Length <= room) return name;
        string ext = Path.GetExtension(name), stem = Path.GetFileNameWithoutExtension(name);
        int keep = Math.Max(room - ext.Length, 12);
        string tail = DatesTailRx().IsMatch(stem) ? stem[^Math.Min(17, stem.Length)..] : "";
        string head = stem[..Math.Min(stem.Length, Math.Max(keep - tail.Length - 1, 1))].TrimEnd('_');
        return (tail.Length > 0 ? $"{head}_{tail.TrimStart('_')}" : stem[..Math.Min(stem.Length, keep)]) + ext;
    }

    /// <summary>Writes a copy into the reports folder; returns the path, "" when no folder is set, or "(not saved: ...)".</summary>
    public static string SaveCopy(string? folder, string name, byte[] data)
    {
        if (string.IsNullOrEmpty(folder)) return "";
        try
        {
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, FitName(folder, name));
            File.WriteAllBytes(target, data);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(not saved: {ex.Message})";
        }
    }

    /// <summary>Local mode: a copy in [reports] output_folder (Python: _save_copy when mode is local).</summary>
    public string SaveLocalCopy(string name, byte[] data) => IsLocal ? SaveCopy(OutputFolder, name, data) : "";

    /// <summary>The folder for the page's "Open folder" button ("" in server mode).</summary>
    public string FolderForPage => IsLocal && !string.IsNullOrEmpty(OutputFolder) ? OutputFolder! : "";

    /// <summary>Opens a file or folder with its default app (Word, Excel, Explorer).</summary>
    public static void ShellOpen(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    /// <summary>The facts and wording of a report, so "Save to history" can store it later (kept like the report).</summary>
    public void KeepSnapshot(string token, System.Text.Json.Nodes.JsonObject facts, System.Text.Json.Nodes.JsonObject text, string location, string units, string scope)
    {
        try
        {
            var snap = new System.Text.Json.Nodes.JsonObject
            {
                ["facts"] = facts.DeepClone(), ["text"] = text.DeepClone(), ["location"] = location, ["units"] = units, ["scope"] = scope,
            };
            File.WriteAllText(Path.Combine(Folder, token + ".hist.json"), snap.ToJsonString(), new UTF8Encoding(false));
        }
        catch (Exception) { /* the report is still served without it */ }
    }

    /// <summary>The snapshot kept with a report (KeepSnapshot), or null.</summary>
    public static System.Text.Json.Nodes.JsonObject? Snapshot(string reportPath)
    {
        var p = Path.Combine(Path.GetDirectoryName(reportPath)!, Path.GetFileNameWithoutExtension(reportPath) + ".hist.json");
        try { return File.Exists(p) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p)) as System.Text.Json.Nodes.JsonObject : null; }
        catch (Exception) { return null; }
    }

    /// <summary>The entry the page lists for a generated report.</summary>
    public Dictionary<string, object?> Entry(string token, string name, byte[] blob, string kind, string? savedTo) => new()
    {
        ["token"] = token, ["filename"] = name, ["size"] = blob.Length, ["saved_to"] = savedTo ?? "", ["kind"] = kind,
    };
}
