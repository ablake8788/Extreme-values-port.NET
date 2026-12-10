using System.Globalization;
using System.Text;

namespace TitaniumAnalytics.Core.Config;

/// <summary>
/// The app's settings, read exactly like the Python app (server_settings.get_setting), so the existing
/// config.ini and config.local.ini files keep working unchanged. Later wins:
///   config.ini  ->  config.local.ini  ->  environment variables
/// APP_CONFIG and APP_CONFIG_LOCAL may point at other files. Inline comments start with ';' or '#'.
/// </summary>
public sealed class IniSettings
{
    readonly Dictionary<string, Dictionary<string, string>> _data = new(StringComparer.OrdinalIgnoreCase);

    public string RootFolder { get; }
    public IReadOnlyList<string> FilesRead { get; }

    public IniSettings(string rootFolder)
    {
        RootFolder = rootFolder;
        string shared = Environment.GetEnvironmentVariable("APP_CONFIG") is { Length: > 0 } a ? a : Path.Combine(rootFolder, "config.ini");
        string local = Environment.GetEnvironmentVariable("APP_CONFIG_LOCAL") is { Length: > 0 } b ? b : Path.Combine(rootFolder, "config.local.ini");
        var read = new List<string>();
        foreach (var f in new[] { shared, local })
            if (File.Exists(f)) { Load(File.ReadAllText(f, Encoding.UTF8)); read.Add(f); }
        FilesRead = read;
    }

    /// <summary>Settings from INI text only (tests).</summary>
    public IniSettings(string rootFolder, string iniText) { RootFolder = rootFolder; FilesRead = []; Load(iniText); }

    void Load(string text)
    {
        string section = "DEFAULT";
        string? lastKey = null;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            string line = raw.TrimStart('﻿');
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#')) continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                section = trimmed[1..^1].Trim();
                if (!_data.ContainsKey(section)) _data[section] = new(StringComparer.OrdinalIgnoreCase);
                lastKey = null;
                continue;
            }
            if (char.IsWhiteSpace(line[0]) && lastKey is not null && _data.TryGetValue(section, out var cont))
            {
                cont[lastKey] = (cont[lastKey] + "\n" + StripComment(trimmed)).Trim();   // continuation line
                continue;
            }
            int eq = trimmed.IndexOfAny(['=', ':']);
            if (eq <= 0) continue;
            string key = trimmed[..eq].Trim().ToLowerInvariant();
            string value = StripComment(trimmed[(eq + 1)..]).Trim();
            if (!_data.TryGetValue(section, out var sec)) _data[section] = sec = new(StringComparer.OrdinalIgnoreCase);
            sec[key] = value;
            lastKey = key;
        }
    }

    /// <summary>configparser inline_comment_prefixes=(";", "#"): a ';' or '#' after whitespace starts a comment.</summary>
    static string StripComment(string value)
    {
        for (int i = 1; i < value.Length; i++)
            if ((value[i] == ';' || value[i] == '#') && char.IsWhiteSpace(value[i - 1])) return value[..i];
        return value;
    }

    /// <summary>One setting: environment variable &gt; config.local.ini &gt; config.ini &gt; default.</summary>
    public string? Get(string? env, string section, string key, string? fallback = null)
    {
        if (env is not null && Environment.GetEnvironmentVariable(env) is { } e && e.Trim() != "") return e.Trim();
        if (_data.TryGetValue(section, out var sec) && sec.TryGetValue(key, out var v) && v.Trim() != "") return v.Trim();
        return fallback;
    }

    public string GetString(string? env, string section, string key, string fallback = "") => Get(env, section, key) ?? fallback;

    public int GetInt(string? env, string section, string key, int fallback) =>
        int.TryParse(Get(env, section, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public double GetDouble(string? env, string section, string key, double fallback) =>
        double.TryParse(Get(env, section, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public bool GetBool(string? env, string section, string key, bool fallback) => Truthy(Get(env, section, key), fallback);

    public static bool Truthy(string? value, bool fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";

    /// <summary>A path setting: relative paths are taken from the root folder.</summary>
    public string? GetPath(string? env, string section, string key)
    {
        var p = Get(env, section, key);
        if (string.IsNullOrEmpty(p)) return null;
        p = Environment.ExpandEnvironmentVariables(p);
        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(RootFolder, p));
    }
}

/// <summary>Form defaults and limits (Python: app/config.py Config).</summary>
public sealed class AnalysisDefaults
{
    public string UploadDir { get; init; } = "uploads";
    public int MaxUploadMb { get; init; } = 25;
    public int LargeResultRows { get; init; } = 50000;
    public double K_E { get; init; } = 2.0;
    public double K_P { get; init; } = 1.0;
    public int N_P { get; init; } = 3;
    public int N_M { get; init; } = 7;
    public double K_M { get; init; } = 1.2;
    public int N_EXIT { get; init; } = 1;
    public int WINDOW { get; init; } = 20;
    public double EWMA_ALPHA { get; init; } = 0.3;
    public double PERCENTILE_P { get; init; } = 0.01;
    public double K_IQR { get; init; } = 1.5;
    public int ROC_WINDOW { get; init; } = 1;
    public int ROC_BASELINE_WINDOW { get; init; } = 20;
    public double ROC_K { get; init; } = 2.0;
    public int FREQUENCY_WINDOW { get; init; } = 10;
    public int FREQUENCY_MIN_COUNT { get; init; } = 2;
    public double MAX_GAP_MINUTES { get; init; } = 30.0;
    public double W_MAGNITUDE { get; init; } = 0.4;
    public double W_DURATION { get; init; } = 0.4;
    public double W_FREQUENCY { get; init; } = 0.2;
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 5100;
    public string Mode { get; init; } = "local";

    public static AnalysisDefaults From(IniSettings ini) => new()
    {
        UploadDir = ini.GetPath(null, "data", "upload_folder") ?? Path.Combine(ini.RootFolder, "uploads"),
        MaxUploadMb = ini.GetInt(null, "data", "max_upload_mb", 25),
        LargeResultRows = ini.GetInt(null, "data", "large_result_rows", 50000),
        K_E = ini.GetDouble(null, "defaults", "k_e", 2.0),
        K_P = ini.GetDouble(null, "defaults", "k_p", 1.0),
        N_P = ini.GetInt(null, "defaults", "n_p", 3),
        N_M = ini.GetInt(null, "defaults", "n_m", 7),
        K_M = ini.GetDouble(null, "defaults", "k_m", 1.2),
        N_EXIT = ini.GetInt(null, "defaults", "n_exit", 1),
        WINDOW = ini.GetInt(null, "defaults", "window", 20),
        EWMA_ALPHA = ini.GetDouble(null, "defaults", "ewma_alpha", 0.3),
        PERCENTILE_P = ini.GetDouble(null, "defaults", "percentile_p", 0.01),
        K_IQR = ini.GetDouble(null, "defaults", "k_iqr", 1.5),
        ROC_WINDOW = ini.GetInt(null, "defaults", "roc_window", 1),
        ROC_BASELINE_WINDOW = ini.GetInt(null, "defaults", "roc_baseline_window", 20),
        ROC_K = ini.GetDouble(null, "defaults", "roc_k", 2.0),
        FREQUENCY_WINDOW = ini.GetInt(null, "defaults", "frequency_window", 10),
        FREQUENCY_MIN_COUNT = ini.GetInt(null, "defaults", "frequency_min_count", 2),
        MAX_GAP_MINUTES = ini.GetDouble(null, "defaults", "max_gap_minutes", 30.0),
        W_MAGNITUDE = ini.GetDouble(null, "defaults", "w_magnitude", 0.4),
        W_DURATION = ini.GetDouble(null, "defaults", "w_duration", 0.4),
        W_FREQUENCY = ini.GetDouble(null, "defaults", "w_frequency", 0.2),
        Host = ini.GetString(null, "app", "host", "127.0.0.1"),
        Port = ini.GetInt(null, "app", "port", 5100),
        Mode = ini.GetString("APP_MODE", "app", "mode", "local").ToLowerInvariant(),
    };
}
