using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TitaniumAnalytics.Core.Analysis;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Data;

/// <summary>
/// Port of history_writer.py: saves every analysis ("scenario") and report to the report history database.
///   upload / Live load -> Remember(): file name next to the upload
///   /api/analyze       -> SaveAnalysisAsync():
///                           now        ta.Site / ta.Sensor (found or added), ta.SourceFile (once per file + sensor),
///                                      ta.AnalysisRun -> run id
///                           background stg.RawReading + ta.usp_LoadRawReadings (new file only),
///                                      ta.ResultFile (CSV) + stg.AnalysisResult + ta.usp_LoadAnalysisResults, ta.TimeGap
///   reports            -> SaveReportsAsync(): ta.ReferenceDocument (once), ta.Report per file
/// It never breaks the app: when SQL Server cannot be reached the analysis still works and
/// {"error": ...} is returned.
/// </summary>
public sealed partial class HistoryWriter(Func<HistorySettings> settings, IHistoryConnectionFactory connections,
                                          string staticFolder, Action<string>? log = null)
{
    public static readonly string[] ResultColumns =
    [
        "Timestamp", "Value", "AbnormalChangeFlag", "ConfirmedShiftFlag", "DeltaLower", "DeltaLower_pct",
        "DeltaUpper", "DeltaUpper_pct", "DeltaX", "EventEndTime", "EventStartTime", "ExtremeDirection",
        "ExtremeFlag", "FrequencyCount", "LowerLimit", "MaterialChangeFlag", "MaterialExtremeFlag",
        "MaterialityScore", "MeanZ_event", "MovingAverage", "PersistenceCount", "ROC", "ROC_MeanBaseline",
        "ROC_StdDev", "ROC_ZScore", "RollingStdDev", "State", "UpperLimit", "ZScore", "TimeGap_min", "Day/Night",
    ];
    public const string OutsideColumn = "OutsideTemperature";

    static readonly Dictionary<string, string> SensorMeta = new()
    {
        ["sensorid"] = "SensorExternalId", ["sensorcategory"] = "SensorCategory", ["sensorlocation"] = "SensorLocation",
        ["location"] = "SensorLocation", ["networkid"] = "NetworkId", ["customer"] = "Customer",
        ["customername"] = "Customer", ["address"] = "Address",
    };
    static readonly Dictionary<string, int> MetaSizes = new()
    {
        ["SensorExternalId"] = 64, ["SensorCategory"] = 100, ["SensorLocation"] = 300, ["NetworkId"] = 64, ["Customer"] = 150, ["Address"] = 300,
    };
    static readonly Dictionary<string, (string Measurement, string Symbol)> Units = new()
    {
        ["fahrenheit"] = ("Temperature", "°F"), ["celsius"] = ("Temperature", "°C"), ["kelvin"] = ("Temperature", "K"),
        ["percent"] = ("Percent", "%"), ["%"] = ("Percent", "%"), ["%rh"] = ("Humidity", "%RH"),
        ["psi"] = ("Pressure", "psi"), ["pa"] = ("Pressure", "Pa"), ["kw"] = ("Power", "kW"), ["kwh"] = ("Energy", "kWh"),
        ["cfm"] = ("Airflow", "cfm"), ["ppm"] = ("Concentration", "ppm"),
    };
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly List<Task> _background = [];
    /// <summary>Saves load one at a time (two sensors of one file would otherwise lock the same staging tables).</summary>
    static readonly SemaphoreSlim SaveGate = new(1, 1);
    readonly LinkedList<string> _recent = new();

    /// <summary>The last background save messages (newest last), for /api/history/save-log.</summary>
    public IReadOnlyList<string> RecentLog() { lock (_recent) return [.. _recent]; }

    void Note(string message)
    {
        lock (_recent)
        {
            _recent.AddLast($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}");
            while (_recent.Count > 50) _recent.RemoveFirst();
        }
        log?.Invoke(message);
    }

    public bool IsEnabled { get { try { return settings().Enabled; } catch (Exception) { return false; } } }

    // ------------------------------------------------------------------ upload side-car
    static string MetaPath(string upload) => upload + ".meta.json";

    /// <summary>Keeps the original file name (upload) or the Live site / point next to the uploaded file.</summary>
    public static void Remember(string upload, Dictionary<string, object?> info)
    {
        try { File.WriteAllText(MetaPath(upload), JsonSerializer.Serialize(info), Encoding.UTF8); } catch (IOException) { }
    }

    public static Dictionary<string, JsonNode?> Recall(string upload)
    {
        try { return JsonNode.Parse(File.ReadAllText(MetaPath(upload)))?.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value?.DeepClone()) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    public static void Forget(string upload) { try { File.Delete(MetaPath(upload)); } catch (IOException) { } }

    // ------------------------------------------------------------------ helpers
    static byte[] Sha(byte[] data) => SHA256.HashData(data);
    static readonly JsonSerializerOptions JsonOpts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>JSON with NaN / inf as null (SQL Server's ISJSON rejects NaN).</summary>
    public static string Json(object? o) => JsonSerializer.Serialize(Clean(o), JsonOpts);

    static object? Clean(object? o) => o switch
    {
        double d => double.IsFinite(d) ? d : null,
        JsonNode n => n,
        IDictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => Clean(kv.Value)),
        string s => s,
        System.Collections.IEnumerable e => e.Cast<object?>().Select(Clean).ToList(),
        _ => o,
    };

    static string? Text(object? v) => v switch
    {
        null => null,
        bool b => b ? "True" : "False",
        DateTime t => t.ToString("yyyy-MM-dd HH:mm:ss", Inv),
        int or long => Convert.ToString(v, Inv),
        double d => double.IsFinite(d) ? Py.FloatRepr(d) : null,
        _ => Py.Str(v).Trim() is var s && s is "" or "nan" or "NaT" or "None" ? null : s.Length > 60 ? s[..60] : s,
    };

    static string? ValueText(object? v)
    {
        double f = v switch { null => double.NaN, double d => d, _ => Py.ToNumber(v) };
        return double.IsFinite(f) ? f.ToString("F6", Inv) : null;
    }

    static string? DayNight(object? v)
    {
        string s = (v?.ToString() ?? "").Trim();
        s = s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
        return s is "Day" or "Night" ? s : null;
    }

    static bool IsDayNight(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z]", "") == "daynight";

    static DateTime? Dt(object? v)
    {
        string? s = v switch { null => null, JsonNode n => n.ToString(), _ => v.ToString() };
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTimeOffset.TryParse(s, Inv, DateTimeStyles.None, out var dto) && (s.EndsWith('Z') || s.Contains('+')))
            return dto.UtcDateTime.AddTicks(-(dto.UtcDateTime.Ticks % TimeSpan.TicksPerSecond));
        if (!Core.DateParser.TryParse(s, out var t)) return null;
        return t.AddTicks(-(t.Ticks % TimeSpan.TicksPerSecond));
    }

    static double? Num(object? v)
    {
        double f = v switch { null => double.NaN, double d => d, int i => i, long l => l, _ => Py.ToNumber(v) };
        return double.IsFinite(f) ? f : null;
    }

    [GeneratedRegex(@"^(.*?)\s*\[([^\]]+)\]\s*$")] private static partial Regex ChannelRx();
    [GeneratedRegex(@"\s*\(.*\)\s*$")] private static partial Regex ParenRx();
    [GeneratedRegex("[^A-Za-z0-9]+")] private static partial Regex NonAlnumRx();

    /// <summary>'AHU 1 (channel 0) [Fahrenheit]' -> ('AHU 1 (channel 0)', 'Fahrenheit').</summary>
    public static (string Channel, string Unit) SplitChannel(string valueColumn)
    {
        var m = ChannelRx().Match(valueColumn ?? "");
        return m.Success ? (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim()) : ((valueColumn ?? "Value").Trim(), "");
    }

    static string Equipment(string channel) => ParenRx().Replace(channel, "").Trim() is { Length: > 0 } e ? e : channel;
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    Dictionary<string, JsonNode?> BuildInfo()
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(staticFolder, "build_info.json")))!.AsObject().ToDictionary(k => k.Key, k => k.Value?.DeepClone()); }
        catch (Exception) { return []; }
    }

    static async Task<bool> SchemaV12(DbConnection cn, DbTransaction? tx)
    {
        try { return await Sql.ScalarAsync(cn, tx, "SELECT COL_LENGTH('ta.AnalysisResult', 'OutsideTemperature')") is not null; }
        catch (DbException) { return false; }
    }

    /// <summary>Customer / Address / Network Id / Sensor location / SensorCategory / SensorID of the analysed readings.</summary>
    static Dictionary<string, string> SensorMetaFor(string path, string? sheet, Dictionary<string, string?>? filters, AnalysisSummary? summary)
    {
        var outD = new Dictionary<string, string>();
        try
        {
            var df = DataLoader.Read(path, sheet);
            var want = (filters ?? []).Where(kv => !string.IsNullOrEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value!);
            var combos = DataLoader.GroupCombos(df).Select(c => c.values)
                                   .Where(c => want.All(w => (c.TryGetValue(w.Key, out var x) ? x : w.Value) == w.Value)).ToList();
            if (combos.Count > 0)
                foreach (var name in combos[0].Keys)
                    if (SensorMeta.TryGetValue(Py.Norm(name), out var col) && !outD.ContainsKey(col))
                    {
                        var vals = combos.Select(c => c.GetValueOrDefault(name)?.Trim()).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
                        if (vals.Count == 1) outD[col] = Cut(vals[0]!, MetaSizes[col]);
                    }
            foreach (var c in df.Columns)
                if (SensorMeta.TryGetValue(Py.Norm(c.Name), out var col) && !outD.ContainsKey(col) && c.Type == ColumnType.Object)
                {
                    var vals = c.NonBlankText().Where(v => v != "").Distinct().ToList();
                    if (vals.Count == 1) outD[col] = Cut(vals[0], MetaSizes[col]);
                }
        }
        catch (Exception) { /* details are a bonus */ }
        if (!outD.ContainsKey("SensorExternalId") && summary?.Series is { Count: 1 } s
            && s[0].SensorId.Trim() is { Length: > 0 } sid && !sid.Contains("sensor", StringComparison.OrdinalIgnoreCase))
            outD["SensorExternalId"] = Cut(sid, 64);
        return outD;
    }

    static (string? Name, List<object?>? Values) OutsideValues(Dictionary<string, List<object?>>? extras, int n)
    {
        foreach (var (name, vals) in extras ?? [])
            if (DataLoader.IsReferenceName(name) && vals.Count == n && vals.Any(v => v is not null)) return (name, vals);
        return (null, null);
    }

    static async Task<int> SiteId(DbConnection cn, DbTransaction tx, string name, string? tz)
    {
        var id = await Sql.ScalarAsync(cn, tx, "SELECT SiteId FROM ta.Site WHERE SiteName = ?", name)
                 ?? await Sql.ScalarAsync(cn, tx, "INSERT INTO ta.Site (SiteName, Timezone) OUTPUT INSERTED.SiteId VALUES (?, ?)",
                                          name, string.IsNullOrEmpty(tz) ? "UTC" : tz);
        return Convert.ToInt32(id, Inv);
    }

    static string? FileSite(Dictionary<string, List<object?>>? extras)
    {
        foreach (var (name, vals) in extras ?? [])
            if (Py.Norm(name) is "site" or "sitename")
            {
                var found = vals.Where(v => v is not null && v.ToString() != "").Select(v => v!.ToString()!.Trim()).Distinct().ToList();
                return found.Count == 1 ? found[0] : null;
            }
        return null;
    }

    static string? O(Dictionary<string, JsonNode?> origin, string key) => origin.TryGetValue(key, out var v) && v is not null ? v.ToString() : null;

    async Task<int> SensorId(DbConnection cn, DbTransaction tx, HistorySettings s, string valueColumn,
                             Dictionary<string, JsonNode?> origin, string? timezone, Dictionary<string, string> meta, bool v12)
    {
        var (channel, unit) = SplitChannel(valueColumn);
        channel = Cut(channel, 150);
        if (!v12) meta = [];
        meta.TryGetValue("SensorExternalId", out var ext);
        bool live = O(origin, "type") == "Live";
        int? site = null;
        string tz = O(origin, "timezone") ?? timezone ?? "UTC";
        if (live) site = await SiteId(cn, tx, Cut(O(origin, "site_name") ?? O(origin, "site_id") ?? "Live", 100), tz);
        else if (O(origin, "site_name") is { } sn) site = await SiteId(cn, tx, Cut(sn, 100), tz);
        object? sid;
        if (ext is not null)
            sid = site is null
                ? await Sql.ScalarAsync(cn, tx, "SELECT TOP (1) SensorId FROM ta.Sensor WHERE ChannelName = ? AND SensorExternalId = ? ORDER BY SensorId", channel, ext)
                : await Sql.ScalarAsync(cn, tx, "SELECT SensorId FROM ta.Sensor WHERE SiteId = ? AND ChannelName = ? AND SensorExternalId = ?", site, channel, ext);
        else if (site is not null)
            sid = await Sql.ScalarAsync(cn, tx, "SELECT SensorId FROM ta.Sensor WHERE SiteId = ? AND ChannelName = ?", site, channel);
        else
            sid = await Sql.ScalarAsync(cn, tx, "SELECT TOP (1) SensorId FROM ta.Sensor WHERE ChannelName = ? ORDER BY SensorId", channel);
        if (sid is not null)
        {
            var cols = meta.Keys.Where(c => c != "SensorExternalId").ToList();
            if (cols.Count > 0)
                await Sql.ExecAsync(cn, tx, "UPDATE ta.Sensor SET " + string.Join(", ", cols.Select(c => $"{c} = COALESCE({c}, ?)")) + " WHERE SensorId = ?",
                                    [.. cols.Select(c => (object?)meta[c]), Convert.ToInt32(sid, Inv)]);
            return Convert.ToInt32(sid, Inv);
        }
        site ??= await SiteId(cn, tx, s.DefaultSite is { Length: > 0 } d ? d : "Uploaded files", timezone ?? "UTC");
        if (unit.Length == 0) unit = O(origin, "units") ?? "";
        var (measurement, symbol) = Units.TryGetValue(unit.Trim().ToLowerInvariant(), out var u) ? u : (O(origin, "quantity") ?? "Value", (string?)null);
        string equipment = O(origin, "equipment") ?? Equipment(channel);
        var extra = meta.Keys.ToList();
        var id = await Sql.ScalarAsync(cn, tx,
            "INSERT INTO ta.Sensor (SiteId, EquipmentName, ChannelName, Measurement, UnitName, UnitSymbol"
            + string.Concat(extra.Select(c => ", " + c)) + ") OUTPUT INSERTED.SensorId VALUES ("
            + string.Join(", ", Enumerable.Repeat("?", 6 + extra.Count)) + ")",
            [site, Cut(equipment, 100), channel, Cut(string.IsNullOrEmpty(measurement) ? "Value" : measurement, 50),
             unit.Length > 0 ? Cut(unit, 30) : null, symbol, .. extra.Select(c => (object?)meta[c])]);
        return Convert.ToInt32(id, Inv);
    }

    static async Task<(int Id, bool LoadRaw)> SourceFile(DbConnection cn, DbTransaction tx, int sensorId, string path,
                                                         Dictionary<string, JsonNode?> origin, string? sheet, object header)
    {
        byte[] data = await File.ReadAllBytesAsync(path);
        byte[] sha = Sha(data);
        var rows = await Sql.QueryAsync(cn, tx, "SELECT SourceFileId, LoadStatus FROM ta.SourceFile WHERE FileSha256 = ? AND SensorId = ?", sha, sensorId);
        if (rows.Count > 0) return (Convert.ToInt32(rows[0]["SourceFileId"], Inv), rows[0]["LoadStatus"]?.ToString() != "Loaded");
        bool live = O(origin, "type") == "Live";
        string name = Cut(O(origin, "filename") ?? Path.GetFileName(path), 260);
        if (live && !name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) name = Cut(name, 255) + ".csv";
        string ext = Cut((Path.GetExtension(name) is { Length: > 0 } e ? e : Path.GetExtension(path) is { Length: > 0 } pe ? pe : ".csv").ToLowerInvariant(), 10);
        string? sref = live ? Json(new[] { "site_id", "site_name", "point_id", "point_name", "units", "timezone", "date_from", "date_to", "first", "last" }
                                   .ToDictionary(k => k, k => (object?)(origin.TryGetValue(k, out var v) ? v : null))) : null;
        var id = await Sql.ScalarAsync(cn, tx,
            "INSERT INTO ta.SourceFile (SensorId, FileName, FileExtension, SheetName, FileSizeBytes, FileSha256, " +
            "FileContent, HeaderJson, SourceType, SourceRef) OUTPUT INSERTED.SourceFileId VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            sensorId, name, ext, string.IsNullOrEmpty(sheet) ? null : sheet, (long)data.Length, sha, data, Json(header),
            live ? "Live" : "Upload", sref);
        return (Convert.ToInt32(id, Inv), true);
    }

    // ------------------------------------------------------------------ analysis
    sealed record Job(HistorySettings Settings, int RunId, int SourceFileId, bool LoadRaw, string Path, string? Sheet,
                      string? TimestampColumn, string ValueColumn, AnalysisTable Table, List<object?>? DayNightValues,
                      GapsInfo? Gaps, string FileLabel, Dictionary<string, string?>? Filters, bool V12,
                      string? OutsideColumnName, List<object?>? Outside);

    /// <summary>
    /// Saves one analysis run. Returns {"run_id", "status"} or {"error"}; null when the history is off
    /// (or, without onDemand, when auto_save is false - the user then clicks "Save to history").
    /// </summary>
    public async Task<Dictionary<string, object?>?> SaveAnalysisAsync(AnalysisRun run, AnalysisRequest req, string? user,
                                                                       string? timezone, bool onDemand = false)
    {
        HistorySettings s;
        try { s = settings(); } catch (Exception ex) { return new() { ["error"] = ex.Message }; }
        if (!s.Enabled || !(onDemand || s.AutoSave)) return null;
        if ((run.Series.Groups ?? []).Distinct().Count() > 1)
            return new() { ["error"] = "All sites is chosen at step 2 - choose one site to save it to history (each site is saved as its own run)." };
        string path = run.FilePath;
        int runId, sfid; bool loadRaw, v12; string? outsideCol; List<object?>? outside;
        Dictionary<string, JsonNode?> origin;
        try
        {
            origin = Recall(path);
            if (FileSite(run.Series.Extras) is { } fs && O(origin, "type") != "Live") origin["site_name"] = fs;
            var summary = run.Result.Summary;
            string? tz = O(origin, "timezone") ?? timezone;
            var header = new Dictionary<string, object?>
            {
                ["columns"] = origin.GetValueOrDefault("columns"), ["value_column"] = req.ValueColumn, ["timestamp_column"] = req.TimestampColumn,
            };
            var info = BuildInfo();
            var filters = req.Filters;
            (outsideCol, outside) = OutsideValues(run.Series.Extras, run.Result.Table.Count);
            await using var cn = connections.Create(s);
            await cn.OpenAsync();
            await using var tx = await cn.BeginTransactionAsync();
            v12 = await SchemaV12(cn, tx);
            var meta = v12 && O(origin, "type") != "Live" ? SensorMetaFor(path, req.Sheet, filters, summary) : [];
            int sensor = await SensorId(cn, tx, s, req.ValueColumn, origin, tz, meta, v12);
            (sfid, loadRaw) = await SourceFile(cn, tx, sensor, path, origin, req.Sheet, header);
            var parameters = req.Data.Where(kv => kv.Key != "token").ToDictionary(kv => kv.Key, kv => (object?)kv.Value?.DeepClone());
            DateTime? dateFrom = Dt(req.DateFrom), dateTo = Dt(req.DateTo);
            if (dateFrom is not null && dateTo is not null && dateFrom > dateTo) (dateFrom, dateTo) = (dateTo, dateFrom);
            var ep = run.Ext; var cp = run.Chg; var w = run.Weights;
            string? build = info.GetValueOrDefault("build")?.ToString();
            var args = new List<object?>
            {
                sfid, sensor, req.Sheet is null ? null : Cut(req.Sheet, 128), req.TimestampColumn is null ? null : Cut(req.TimestampColumn, 150),
                Cut(req.ValueColumn, 150), dateFrom, dateTo, Cut(ep.BaselineMethod, 20), ep.Window,
                ep.EwmaAlpha, ep.KE, ep.KP, ep.NP, ep.NM, ep.KM, ep.NExit, ep.PercentileP, ep.KIqr,
                cp.RocWindow, cp.RocBaselineWindow, cp.RocK, cp.FrequencyWindow, cp.FrequencyMinCount,
                w.WMagnitude, w.WDuration, w.WFrequency, ep.MaxGapMinutes,
                summary.SkippedReadings, summary.ReadingsInFile, Json(parameters), JsonSerializer.Serialize(summary, JsonOpts),
                build is not null && build.All(char.IsDigit) && build.Length > 0 ? int.Parse(build, Inv) : null,
                info.GetValueOrDefault("version")?.ToString() is { } ver ? Cut(ver, 20) : null,
                info.GetValueOrDefault("commit")?.ToString() is { } com ? Cut(com, 40) : null,
            };
            if (!string.IsNullOrEmpty(user)) args.Add(Cut(user, 128));
            if (v12) { args.Add(filters is null ? null : Json(filters)); args.Add(string.IsNullOrEmpty(outsideCol) ? null : Cut(outsideCol, 150)); }
            var id = await Sql.ScalarAsync(cn, tx,
                "INSERT INTO ta.AnalysisRun (SourceFileId, SensorId, SheetName, TimestampColumn, ValueColumn, " +
                "DateFrom, DateTo, BaselineMethod, WindowSize, EwmaAlpha, K_E, K_P, N_P, N_M, K_M, N_Exit, " +
                "PercentileP, K_IQR, RocWindow, RocBaselineWindow, RocK, FrequencyWindow, FrequencyMinCount, " +
                "W_Magnitude, W_Duration, W_Frequency, MaxGapMinutes, SkippedReadings, ReadingsInFile, " +
                "ParametersJson, SummaryJson, AppBuild, AppVersion, GitCommit"
                + (string.IsNullOrEmpty(user) ? "" : ", RunBy") + (v12 ? ", FiltersJson, OutsideColumn" : "")
                + ") OUTPUT INSERTED.AnalysisRunId VALUES (" + string.Join(", ", Enumerable.Repeat("?", args.Count)) + ")",
                [.. args]);
            runId = Convert.ToInt32(id, Inv);
            await tx.CommitAsync();
        }
        catch (Exception ex)
        {
            Note($"History: analysis not saved: {ex.Message}");
            return new() { ["error"] = SafeMsg(ex) };
        }

        string? dnCol = run.Series.Extras.Keys.FirstOrDefault(IsDayNight);
        var job = new Job(s, runId, sfid, loadRaw, path, req.Sheet, req.TimestampColumn, req.ValueColumn, run.Result.Table,
                          dnCol is null ? null : run.Series.Extras[dnCol], run.Gaps,
                          ResultsName(run.Result.Table, O(origin, "filename") ?? Path.GetFileNameWithoutExtension(path)),
                          req.Filters, v12, outsideCol, outside);
        if (s.Background)
        {
            lock (_background) { _background.RemoveAll(t => t.IsCompleted); _background.Add(Task.Run(() => RunJobAsync(job))); }
            return new() { ["run_id"] = runId, ["status"] = "saving" };
        }
        bool ok = await RunJobAsync(job);
        return new() { ["run_id"] = runId, ["status"] = ok ? "saved" : "failed" };
    }

    /// <summary>Waits for the background saves (tests, shutdown).</summary>
    public Task WaitAsync(TimeSpan timeout)
    {
        Task[] all;
        lock (_background) all = [.. _background];
        return Task.WhenAny(Task.WhenAll(all), Task.Delay(timeout));
    }

    static string SafeMsg(Exception ex) => Cut(ex.Message.Replace("\n", " "), 300);

    static string ResultsName(AnalysisTable table, string baseName)
    {
        string b = NonAlnumRx().Replace(baseName, "_").Trim('_');
        b = b.Length == 0 ? "results" : Cut(b, 60);
        var times = table.Timestamp.Times?.Where(t => t is not null).Select(t => t!.Value).ToList();
        return times is { Count: > 0 }
            ? $"extreme_results_{b}_{times.Min():yyyyMMdd}-{times.Max():yyyyMMdd}.csv"
            : $"extreme_results_{b}.csv";
    }

    async Task<bool> RunJobAsync(Job job)
    {
        await SaveGate.WaitAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Note($"History: run {job.RunId} - loading {job.Table.Count} readings ...");
            bool ok = await RunJobCoreAsync(job);
            if (ok) Note($"History: run {job.RunId} saved ({job.Table.Count} readings, {sw.Elapsed.TotalSeconds:F1} s).");
            return ok;
        }
        finally { SaveGate.Release(); }
    }

    async Task<bool> RunJobCoreAsync(Job job)
    {
        string step = "connect";
        DbConnection cn;
        try { cn = connections.Create(job.Settings); await cn.OpenAsync(); }
        catch (Exception ex) { Note($"History: run {job.RunId} not completed ({step}): {ex.Message}"); return false; }
        await using (cn)
        {
            try
            {
                if (job.LoadRaw)
                {
                    step = "raw readings";
                    await using var t1 = await cn.BeginTransactionAsync();
                    await LoadRawAsync(cn, t1, job);
                    await t1.CommitAsync();
                }
                step = "results";
                await using (var t2 = await cn.BeginTransactionAsync())
                {
                    await LoadResultsAsync(cn, t2, job);
                    await t2.CommitAsync();
                }
                if (job.Gaps is { Items.Count: > 0 })
                {
                    step = "time gaps";
                    await using var t3 = await cn.BeginTransactionAsync();
                    await LoadGapsAsync(cn, t3, job);
                    await t3.CommitAsync();
                }
                return true;
            }
            catch (Exception ex)
            {
                Note($"History: run {job.RunId} not completed ({step}): {ex.Message}");
                try
                {
                    await Sql.ExecAsync(cn, null, "UPDATE ta.AnalysisRun SET Status = 'Failed' WHERE AnalysisRunId = ?", job.RunId);
                    if (step == "raw readings")
                        await Sql.ExecAsync(cn, null, "UPDATE ta.SourceFile SET LoadStatus = 'Failed', LoadMessage = ? WHERE SourceFileId = ?",
                                            Cut($"App load failed: {SafeMsg(ex)}", 1000), job.SourceFileId);
                }
                catch (Exception) { }
                return false;
            }
        }
    }

    /// <summary>The whole file's readings of the chosen column, as stg.RawReading rows (text).</summary>
    static List<object?[]> RawRows(Job job)
    {
        var df = DataLoader.Read(job.Path, job.Sheet);
        var s = DataLoader.ExtractSeries(df, job.TimestampColumn, job.ValueColumn, filters: job.Filters);
        var src = s.Meta.SourceRows;
        var utc = s.Meta.UtcSeconds;
        var ctx = s.Meta.Context;
        string? tzCol = ctx.Keys.FirstOrDefault(c => c.Trim().ToLowerInvariant() is "timezone" or "time zone" or "tz");
        string? dnCol = ctx.Keys.FirstOrDefault(IsDayNight);
        var (_, outside) = job.V12 ? OutsideValues(s.Extras, s.Values.Length) : (null, null);
        var rows = new List<object?[]>();
        var seen = new HashSet<int>();
        for (int i = 0; i < s.Values.Length; i++)
        {
            var t = s.Timestamps.Times?[i];
            int r = src?[i] ?? i + 2;
            if (!seen.Add(r)) continue;
            var row = new List<object?>
            {
                job.SourceFileId, r,
                t?.ToString("yyyy-MM-dd HH:mm:ss", Inv), t?.ToString("HH:mm:ss", Inv),
                tzCol is not null && ctx[tzCol][i] is { } tz ? Cut(tz.ToString()!, 64) : null,
                utc is not null ? Py.RoundInt(utc[i]).ToString(Inv) : null,
                dnCol is not null ? DayNight(ctx[dnCol][i]) : null,
                ValueText(s.Values[i]),
            };
            if (job.V12) row.Add(outside is not null ? ValueText(outside[i]) : null);
            rows.Add([.. row]);
        }
        return rows;
    }

    static async Task LoadRawAsync(DbConnection cn, DbTransaction tx, Job job)
    {
        var rows = RawRows(job);
        await Sql.ExecAsync(cn, tx, "DELETE FROM stg.RawReading WHERE SourceFileId = ?", job.SourceFileId);
        var cols = new List<string> { "SourceFileId", "SourceRowNumber", "DateText", "TimeText", "TimezoneText", "EpochText", "DayNightText", "ValueText" };
        if (job.V12) cols.Add("OutsideTempText");
        await Sql.InsertManyAsync(cn, tx, "stg.RawReading", cols, rows);
        await Sql.ExecAsync(cn, tx, "EXEC ta.usp_LoadRawReadings @SourceFileId = ?", job.SourceFileId);
    }

    /// <summary>The results CSV (same columns and order as the Python app).</summary>
    static (List<string> Header, List<object?[]> Rows) ResultsFrame(Job job)
    {
        var t = job.Table;
        var header = ResultColumns.ToList();
        bool hasOutside = job.OutsideColumnName is not null && job.Outside is not null && job.Outside.Count == t.Count;
        if (hasOutside) header.Add(job.OutsideColumnName!);
        var rows = new List<object?[]>(t.Count);
        for (int i = 0; i < t.Count; i++)
        {
            var r = new object?[header.Count];
            for (int c = 0; c < ResultColumns.Length; c++)
            {
                string name = ResultColumns[c];
                r[c] = name == "Day/Night"
                    ? (job.DayNightValues is not null && job.DayNightValues.Count == t.Count ? DayNight(job.DayNightValues[i]) : null)
                    : name == "Timestamp" ? (object?)t.Timestamp.Times?[i] ?? t.Timestamp.Text(i)
                    : name is "EventStartTime" or "EventEndTime" ? (name == "EventStartTime" ? t.EventStartText(i) : t.EventEndText(i))
                    : t.Cell(name, i) ?? (IsNumericColumn(name) ? double.NaN : null);
            }
            if (hasOutside) r[^1] = Num(job.Outside![i]);
            rows.Add(r);
        }
        return (header, rows);
    }

    static bool IsNumericColumn(string name) => name is not ("State" or "ExtremeDirection" or "Timestamp" or "EventStartTime" or "EventEndTime" or "Day/Night");

    static string CsvCell(object? v) => v switch
    {
        null => "",
        double d => double.IsNaN(d) ? "" : Py.FloatRepr(d),
        bool b => b ? "True" : "False",
        DateTime dt => Py.TimestampStr(dt),
        int or long => Convert.ToString(v, Inv)!,
        _ => v.ToString() is var s && (s!.Contains(',') || s.Contains('"') || s.Contains('\n')) ? "\"" + s.Replace("\"", "\"\"") + "\"" : s!,
    };

    public static byte[] ResultsCsv(List<string> header, List<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", header.Select(h => CsvCell(h)))).Append('\n');
        foreach (var r in rows) sb.Append(string.Join(",", r.Select(CsvCell))).Append('\n');
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];   // utf-8-sig
    }

    static async Task LoadResultsAsync(DbConnection cn, DbTransaction tx, Job job)
    {
        var (header, frame) = ResultsFrame(job);
        byte[] data = ResultsCsv(header, frame);
        var rfid = Convert.ToInt32(await Sql.ScalarAsync(cn, tx,
            "INSERT INTO ta.ResultFile (AnalysisRunId, FileName, Scope, FileSizeBytes, FileSha256, FileContent) " +
            "OUTPUT INSERTED.ResultFileId VALUES (?, ?, 'all', ?, ?, ?)",
            job.RunId, Cut(job.FileLabel, 260), (long)data.Length, Sha(data), data), Inv);
        var names = ResultColumns.ToList();
        if (job.V12) names.Add(OutsideColumn);
        bool hasOut = header.Count > ResultColumns.Length;
        var rows = new List<object?[]>(frame.Count);
        int n = 0;
        foreach (var rec in frame)
        {
            n++;
            var vals = new object?[2 + names.Count];
            vals[0] = rfid; vals[1] = n;
            for (int c = 0; c < ResultColumns.Length; c++) vals[2 + c] = Text(rec[c]);
            vals[3] = ValueText(rec[1]);                           // Value -> DECIMAL(12,4)
            if (job.V12) vals[^1] = hasOut ? ValueText(rec[^1]) : null;
            rows.Add(vals);
        }
        await Sql.InsertManyAsync(cn, tx, "stg.AnalysisResult", ["ResultFileId", "SourceRowNumber", .. names], rows);
        await Sql.ExecAsync(cn, tx, "EXEC ta.usp_LoadAnalysisResults @ResultFileId = ?", rfid);
    }

    static async Task LoadGapsAsync(DbConnection cn, DbTransaction tx, Job job)
    {
        var g = job.Gaps!;
        await Sql.ExecAsync(cn, tx, "DELETE FROM ta.TimeGap WHERE AnalysisRunId = ?", job.RunId);
        var rows = new List<object?[]>();
        foreach (var it in g.Items)
        {
            object? est = it.FirstOrDefault(kv => kv.Key.StartsWith("Est. missing")).Value;
            var ctx = it.Where(kv => kv.Key.StartsWith("Before: ") || kv.Key.StartsWith("After: ")).ToDictionary(kv => kv.Key, kv => kv.Value);
            rows.Add([
                job.RunId, Convert.ToInt32(it["Gap #"], Inv),
                Dt(it.GetValueOrDefault("Before timestamp")), Num(it.GetValueOrDefault("Before value")), it.GetValueOrDefault("Before source row"),
                Dt(it.GetValueOrDefault("After timestamp")), Num(it.GetValueOrDefault("After value")), it.GetValueOrDefault("After source row"),
                Num(it.GetValueOrDefault("Gap minutes")) ?? 0, Num(it.GetValueOrDefault("Gap hours")), est,
                g.IntervalMinutes, Cut(g.MeasuredOn, 12), ctx.Count > 0 ? Json(ctx) : null,
            ]);
        }
        await Sql.InsertManyAsync(cn, tx, "ta.TimeGap",
            ["AnalysisRunId", "GapNumber", "BeforeTime", "BeforeValue", "BeforeSourceRow", "AfterTime", "AfterValue", "AfterSourceRow",
             "GapMinutes", "GapHours", "EstMissingReadings", "IntervalMinutes", "MeasuredOn", "ContextJson"], rows);
    }

    // ------------------------------------------------------------------ reports
    /// <summary>Saves generated report files of one run. Returns {"report_ids"} or {"error"}; null when off / no run.</summary>
    public async Task<Dictionary<string, object?>?> SaveReportsAsync(object? runIdValue, IReadOnlyList<(string Name, byte[] Data)> files,
        JsonObject facts, JsonObject? text, string location, string units, string scope = "all",
        string? referencePath = null, string referenceText = "", string? user = null, bool onDemand = false)
    {
        HistorySettings s;
        try { s = settings(); } catch (Exception ex) { return new() { ["error"] = ex.Message }; }
        if (!s.Enabled || !(onDemand || s.AutoSave)) return null;
        if (!int.TryParse(runIdValue?.ToString(), NumberStyles.Integer, Inv, out int runId)) return null;
        scope = scope is "all" or "page" or "file" ? scope : "all";
        try
        {
            await using var cn = connections.Create(s);
            await cn.OpenAsync();
            await using var tx = await cn.BeginTransactionAsync();
            if (await Sql.ScalarAsync(cn, tx, "SELECT 1 FROM ta.AnalysisRun WHERE AnalysisRunId = ?", runId) is null)
                return new() { ["error"] = $"analysis run {runId} is not in the history database" };
            var resultFile = await Sql.ScalarAsync(cn, tx, "SELECT TOP (1) ResultFileId FROM ta.ResultFile WHERE AnalysisRunId = ? ORDER BY ResultFileId DESC", runId);
            var refId = await ReferenceDocument(cn, tx, referencePath, referenceText);
            string source = text?["source"]?.ToString() ?? "built-in";
            var removed = text?["removed_sentences"] as JsonArray;
            string note = text?["note"]?.ToString() is { Length: > 0 } nt ? nt : removed is { Count: > 0 } ? $"{removed.Count} unverified sentence(s) removed" : "";
            var ids = new List<int>();
            foreach (var (name, data) in files)
            {
                var existing = await Sql.ScalarAsync(cn, tx, "SELECT ReportId FROM ta.Report WHERE AnalysisRunId = ? AND FileSha256 = ?", runId, Sha(data));
                if (existing is not null) { ids.Add(Convert.ToInt32(existing, Inv)); continue; }
                var args = new List<object?>
                {
                    runId, resultFile, refId, Cut(name, 260), location.Length > 0 ? Cut(location, 150) : null, units.Length > 0 ? Cut(units, 10) : null,
                    scope, Dt(facts["period_start"]?.ToString()), Dt(facts["period_end"]?.ToString()),
                    source == "openai" ? "openai" : "built-in",
                    source == "openai" ? text?["model"]?.ToString() is { Length: > 0 } m ? m : null : null,
                    note.Length > 0 ? Cut(note, 500) : null, removed?.Count ?? 0,
                    facts.ToJsonString(), text?.ToJsonString(), (long)data.Length, Sha(data), data,
                };
                if (!string.IsNullOrEmpty(user)) args.Add(Cut(user, 128));
                var id = await Sql.ScalarAsync(cn, tx,
                    "INSERT INTO ta.Report (AnalysisRunId, ResultFileId, ReferenceDocumentId, FileName, LocationLabel, " +
                    "UnitsLabel, Scope, PeriodStart, PeriodEnd, AISource, AIModel, AINote, RemovedSentences, FactsJson, " +
                    "ReportTextJson, FileSizeBytes, FileSha256, ReportContent" + (string.IsNullOrEmpty(user) ? "" : ", GeneratedBy")
                    + ") OUTPUT INSERTED.ReportId VALUES (" + string.Join(", ", Enumerable.Repeat("?", args.Count)) + ")", [.. args]);
                ids.Add(Convert.ToInt32(id, Inv));
            }
            await tx.CommitAsync();
            return new() { ["report_ids"] = ids, ["run_id"] = runId };
        }
        catch (Exception ex)
        {
            Note($"History: report not saved: {ex.Message}");
            return new() { ["error"] = SafeMsg(ex) };
        }
    }

    static async Task<int?> ReferenceDocument(DbConnection cn, DbTransaction tx, string? path, string text)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        byte[] data = await File.ReadAllBytesAsync(path);
        var sha = Sha(data);
        var id = await Sql.ScalarAsync(cn, tx, "SELECT ReferenceDocumentId FROM ta.ReferenceDocument WHERE FileSha256 = ?", sha)
                 ?? await Sql.ScalarAsync(cn, tx, "INSERT INTO ta.ReferenceDocument (FileName, FileSha256, FileContent, ExtractedText) " +
                                                  "OUTPUT INSERTED.ReferenceDocumentId VALUES (?, ?, ?, ?)",
                                          Cut(Path.GetFileName(path), 260), sha, data, string.IsNullOrEmpty(text) ? null : text);
        return Convert.ToInt32(id, Inv);
    }
}
