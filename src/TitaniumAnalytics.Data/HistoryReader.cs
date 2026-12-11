using System.Globalization;
using System.Text.Json.Nodes;

namespace TitaniumAnalytics.Data;

/// <summary>A message for the person using the app.</summary>
public sealed class HistoryReadException(string message) : Exception(message);

/// <summary>
/// Port of history_reader.py (History tab, read only): the sites and sensors with saved runs, the runs
/// in a period of run dates, and the months of data in a run. Nothing here writes to the database.
/// </summary>
public sealed partial class HistoryReader(Func<HistorySettings> settings, IHistoryConnectionFactory connections)
{
    public static readonly (string Key, string Label)[] Periods =
    [
        ("today", "Today"), ("7d", "Last 7 days"), ("30d", "Last 30 days"), ("month", "This month"),
        ("lastmonth", "Last month"), ("year", "This year"), ("all", "All"), ("custom", "Custom dates"),
    ];
    public const int MaxRuns = 500;
    const string SensorIdSql = "CASE WHEN ISJSON(ar.SummaryJson) = 1 THEN JSON_VALUE(ar.SummaryJson, '$.series[0].sensor_id') END";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    async Task<List<Dictionary<string, object?>>> QueryAsync(string sql, params object?[] args)
    {
        var s = settings();
        if (!s.Enabled) throw new HistoryReadException("The history database is switched off ([history] enabled = false).");
        await using var cn = connections.Create(s);
        await cn.OpenAsync();
        return await Sql.QueryAsync(cn, null, sql, args);
    }

    static object? Plain(object? v) => v switch
    {
        decimal d => (double)d,
        double d when double.IsNaN(d) => null,
        DateTime t => t.ToString("yyyy-MM-dd HH:mm:ss", Inv),             // isoformat(sep=" ")
        DateOnly d => d.ToString("yyyy-MM-dd", Inv),
        byte[] => null,
        _ => v,
    };

    /// <summary>First and last day (both included) of a run-date choice; (null, null) = all.</summary>
    public static (DateOnly? First, DateOnly? Last) PeriodRange(string key, string? start = null, string? end = null, DateOnly? today = null)
    {
        var t = today ?? DateOnly.FromDateTime(DateTime.Now);
        switch (key)
        {
            case "today": return (t, t);
            case "7d": return (t.AddDays(-6), t);
            case "30d": return (t.AddDays(-29), t);
            case "month": return (new DateOnly(t.Year, t.Month, 1), t);
            case "lastmonth":
                var last = new DateOnly(t.Year, t.Month, 1).AddDays(-1);
                return (new DateOnly(last.Year, last.Month, 1), last);
            case "year": return (new DateOnly(t.Year, 1, 1), t);
            case "custom":
                var a = Day(start); var b = Day(end);
                if (a is not null && b is not null && a > b) (a, b) = (b, a);
                return (a, b);
            default: return (null, null);
        }
    }

    public static DateOnly? Day(string? v)
    {
        if (string.IsNullOrEmpty(v)) return null;
        string s = v.Length >= 10 ? v[..10] : v;
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d)) return d;
        throw new HistoryReadException($"Not a date: {v} (use YYYY-MM-DD).");
    }

    /// <summary>Local first / last day -> UTC [start, end) for RunAtUtc (stored as UTC without a zone).</summary>
    static (DateTime? A, DateTime? B) UtcBounds(DateOnly? first, DateOnly? last)
    {
        static DateTime Utc(DateOnly d) => TimeZoneInfo.ConvertTimeToUtc(d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
        return (first is { } f ? Utc(f) : null, last is { } l ? Utc(l.AddDays(1)) : null);
    }

    static string? Local(object? v) => v is DateTime t
        ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv)
        : Plain(v)?.ToString();

    public async Task<Dictionary<string, object?>> FiltersAsync()
    {
        var rows = await QueryAsync(
            "SELECT DISTINCT si.SiteName, se.ChannelName, " + SensorIdSql + " AS SensorID " +
            "FROM ta.AnalysisRun AS ar JOIN ta.Sensor AS se ON se.SensorId = ar.SensorId " +
            "JOIN ta.Site AS si ON si.SiteId = se.SiteId ORDER BY si.SiteName, se.ChannelName");
        var sites = rows.Select(r => r["SiteName"] as string).Where(s => !string.IsNullOrEmpty(s)).Distinct().Order(StringComparer.Ordinal).ToList();
        var sensors = rows.Where(r => r["ChannelName"] is string { Length: > 0 })
                          .Select(r => new Dictionary<string, object?> { ["site"] = r["SiteName"], ["sensor"] = r["ChannelName"], ["sensor_id"] = r["SensorID"] ?? "" }).ToList();
        return new()
        {
            ["sites"] = sites, ["sensors"] = sensors,
            ["periods"] = Periods.Select(p => new Dictionary<string, string> { ["key"] = p.Key, ["label"] = p.Label }).ToList(),
        };
    }

    public async Task<List<Dictionary<string, object?>>> ListRunsAsync(DateOnly? first, DateOnly? last, string? site = null,
                                                                       string? sensor = null, string? sensorId = null)
    {
        var (a, b) = UtcBounds(first, last);
        site = string.IsNullOrEmpty(site) ? null : site; sensor = string.IsNullOrEmpty(sensor) ? null : sensor;
        sensorId = string.IsNullOrEmpty(sensorId) ? null : sensorId;
        var rows = await QueryAsync(
            $"SELECT TOP ({MaxRuns}) ar.AnalysisRunId, ar.RunAtUtc, ar.RunBy, ar.Status, ar.AppBuild, " +
            "si.SiteName, se.ChannelName, se.UnitSymbol, sf.FileName, ar.ValueColumn, ar.BaselineMethod, " +
            "x.Readings, x.FirstReading, x.LastReading, x.Extreme, " +
            "(SELECT COUNT(*) FROM ta.Report AS rp WHERE rp.AnalysisRunId = ar.AnalysisRunId) AS Reports, " +
            SensorIdSql + " AS SensorID " +
            "FROM ta.AnalysisRun AS ar " +
            "JOIN ta.SourceFile AS sf ON sf.SourceFileId = ar.SourceFileId " +
            "JOIN ta.Sensor AS se ON se.SensorId = ar.SensorId " +
            "JOIN ta.Site AS si ON si.SiteId = se.SiteId " +
            "OUTER APPLY (SELECT COUNT(*) AS Readings, MIN(r.ReadingTime) AS FirstReading, MAX(r.ReadingTime) AS LastReading, " +
            "             SUM(CASE WHEN r.ExtremeFlag = 1 THEN 1 ELSE 0 END) AS Extreme " +
            "             FROM ta.AnalysisResult AS r WHERE r.AnalysisRunId = ar.AnalysisRunId) AS x " +
            "WHERE (? IS NULL OR ar.RunAtUtc >= ?) AND (? IS NULL OR ar.RunAtUtc < ?) " +
            "  AND (? IS NULL OR si.SiteName = ?) AND (? IS NULL OR se.ChannelName = ?) " +
            "  AND (? IS NULL OR " + SensorIdSql + " = ?) " +
            "ORDER BY ar.RunAtUtc DESC, ar.AnalysisRunId DESC",
            a, a, b, b, site, site, sensor, sensor, sensorId, sensorId);
        return rows.Select(r =>
        {
            var d = r.ToDictionary(kv => kv.Key, kv => Plain(kv.Value));
            d["RunAt"] = Local(r["RunAtUtc"]);
            return d;
        }).ToList();
    }

    public async Task<Dictionary<string, object?>> RunPeriodsAsync(int runId)
    {
        var rows = await QueryAsync(
            "SELECT YEAR(ReadingTime) AS Y, MONTH(ReadingTime) AS M, COUNT(*) AS Readings, " +
            "MIN(ReadingTime) AS FirstReading, MAX(ReadingTime) AS LastReading, " +
            "SUM(CASE WHEN ExtremeFlag = 1 THEN 1 ELSE 0 END) AS Extreme " +
            "FROM ta.AnalysisResult WHERE AnalysisRunId = ? " +
            "GROUP BY YEAR(ReadingTime), MONTH(ReadingTime) ORDER BY Y, M", runId);
        var months = rows.Select(r =>
        {
            int y = Convert.ToInt32(r["Y"], Inv), m = Convert.ToInt32(r["M"], Inv);
            var start = new DateOnly(y, m, 1);
            return new Dictionary<string, object?>
            {
                ["key"] = $"{y:0000}-{m:00}", ["label"] = start.ToString("MMMM yyyy", Inv),
                ["start"] = start.ToString("yyyy-MM-dd", Inv), ["end"] = start.AddMonths(1).ToString("yyyy-MM-dd", Inv),
                ["readings"] = Convert.ToInt32(r["Readings"] ?? 0, Inv), ["extreme"] = Convert.ToInt32(r["Extreme"] ?? 0, Inv),
                ["first"] = Plain(r["FirstReading"]), ["last"] = Plain(r["LastReading"]),
            };
        }).ToList();
        return new()
        {
            ["run_id"] = runId, ["first"] = months.FirstOrDefault()?["first"], ["last"] = months.LastOrDefault()?["last"],
            ["readings"] = months.Sum(m => (int)m["readings"]!), ["months"] = months,
        };
    }
}
