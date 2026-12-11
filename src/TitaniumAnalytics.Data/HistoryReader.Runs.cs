using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Engine;

namespace TitaniumAnalytics.Data;

/// <summary>A saved run read back from the history database: its results as an analysis table.</summary>
public sealed class SavedRun
{
    public required int RunId { get; init; }
    public required Dictionary<string, object?> Info { get; init; }
    public required JsonObject Parameters { get; init; }
    public required JsonObject Summary { get; init; }
    public required AnalysisTable Table { get; init; }
    /// <summary>Day/Night of each row (the saved column).</summary>
    public required List<string?> DayNight { get; init; }
}

/// <summary>history_reader.py: run_info, load_table, gap_count (the History tab's report and summary chart).</summary>
public sealed partial class HistoryReader
{
    static readonly string[] FlagColumns = ["AbnormalChangeFlag", "ConfirmedShiftFlag", "ExtremeFlag", "MaterialChangeFlag", "MaterialExtremeFlag"];
    const string V12RunColumns = "ar.OutsideColumn, ar.FiltersJson, se.SensorExternalId, se.SensorCategory, se.SensorLocation, " +
                                 "se.NetworkId, se.Customer, se.Address, ";

    /// <summary>The database has the 1.2 columns (outside temperature, sensor details).</summary>
    public async Task<bool> SchemaV12Async()
    {
        try
        {
            var rows = await QueryAsync("SELECT COL_LENGTH('ta.AnalysisResult', 'OutsideTemperature') AS N");
            return rows.Count > 0 && rows[0]["N"] is not null;
        }
        catch (HistoryReadException) { throw; }
        catch (Exception) { return false; }
    }

    static JsonObject ParseJson(object? v)
    {
        if (v is not string s || s.Length == 0) return [];
        try { return JsonNode.Parse(s) as JsonObject ?? []; } catch (System.Text.Json.JsonException) { return []; }
    }

    public async Task<Dictionary<string, object?>> RunInfoAsync(int runId, bool v12)
    {
        var rows = await QueryAsync(
            "SELECT ar.AnalysisRunId, ar.RunAtUtc, ar.RunBy, ar.Status, ar.ValueColumn, ar.ParametersJson, " +
            (v12 ? V12RunColumns : "") +
            "ar.SummaryJson, ar.MaxGapMinutes, ar.AppBuild, si.SiteName, se.ChannelName, se.UnitSymbol, sf.FileName " +
            "FROM ta.AnalysisRun AS ar " +
            "JOIN ta.SourceFile AS sf ON sf.SourceFileId = ar.SourceFileId " +
            "JOIN ta.Sensor AS se ON se.SensorId = ar.SensorId " +
            "JOIN ta.Site AS si ON si.SiteId = se.SiteId " +
            "WHERE ar.AnalysisRunId = ?", runId);
        if (rows.Count == 0) throw new HistoryReadException($"Run #{runId} is not in the history database.");
        return rows[0];
    }

    public static string? LocalTime(object? utc) => Local(utc);

    static double Num(object? v) => v switch
    {
        null or DBNull => double.NaN,
        decimal d => (double)d,
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        short s => s,
        byte b => b,
        bool b => b ? 1 : 0,
        string s when double.TryParse(s, System.Globalization.NumberStyles.Float, Inv, out var x) => x,
        _ => double.NaN,
    };

    /// <summary>Flags are saved as text ('True' / 'False'), older rows may hold 1 / 0.</summary>
    static bool Flag(object? v) => v switch
    {
        bool b => b,
        null or DBNull => false,
        string s => s.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || (double.TryParse(s, System.Globalization.NumberStyles.Float, Inv, out var x) && x != 0),
        _ => Num(v) is var d && !double.IsNaN(d) && d != 0,
    };

    /// <summary>load_table: the saved results of a run (optionally [start, end)) as an analysis table.</summary>
    public async Task<SavedRun> LoadRunAsync(int runId, DateOnly? start = null, DateOnly? end = null)
    {
        bool v12 = await SchemaV12Async();
        var info = await RunInfoAsync(runId, v12);
        var names = HistoryWriter.ResultColumns.ToList();
        if (v12) names.Add(HistoryWriter.OutsideColumn);
        string cols = string.Join(", ", names.Select(c => c == "Timestamp" ? "a.ReadingTime AS [Timestamp]" : c == "Day/Night" ? "a.DayNight AS [Day/Night]" : $"a.[{c}]"));
        DateTime? a = start?.ToDateTime(TimeOnly.MinValue), b = end?.ToDateTime(TimeOnly.MinValue);
        var rows = await QueryAsync($"SELECT {cols} FROM ta.AnalysisResult AS a WHERE a.AnalysisRunId = ? " +
                                    "AND (? IS NULL OR a.ReadingTime >= ?) AND (? IS NULL OR a.ReadingTime < ?) ORDER BY a.RowNumber",
                                    runId, a, a, b, b);
        int n = rows.Count;
        double[] D(string c) => rows.Select(r => Num(r.GetValueOrDefault(c))).ToArray();
        bool[] F(string c) => rows.Select(r => Flag(r.GetValueOrDefault(c))).ToArray();
        string[] S(string c, string def) => rows.Select(r => r.GetValueOrDefault(c) is string s && s.Length > 0 ? s : r.GetValueOrDefault(c) is null or DBNull ? def : Convert.ToString(r[c], Inv)!).ToArray();
        DateTime? T(object? v) => v is DateTime t ? t : v is DateTimeOffset o ? o.DateTime : v is string s && DateTime.TryParse(s, Inv, System.Globalization.DateTimeStyles.None, out var p) ? p : null;
        var times = rows.Select(r => T(r.GetValueOrDefault("Timestamp"))).ToArray();
        var rowOfTime = new Dictionary<DateTime, int>();
        for (int i = 0; i < n; i++) if (times[i] is { } ti) rowOfTime.TryAdd(ti, i);
        int[] Ev(string c) => rows.Select(r => T(r.GetValueOrDefault(c)) is { } t && rowOfTime.TryGetValue(t, out var k) ? k : -1).ToArray();
        var table = new AnalysisTable
        {
            Timestamp = TimeAxis.FromTimes(times),
            Value = D("Value"), MovingAverage = D("MovingAverage"), RollingStdDev = D("RollingStdDev"), UpperLimit = D("UpperLimit"), LowerLimit = D("LowerLimit"),
            ZScore = D("ZScore"), ExtremeFlag = F("ExtremeFlag"), ExtremeDirection = S("ExtremeDirection", "none"),
            DeltaUpper = D("DeltaUpper"), DeltaLower = D("DeltaLower"), DeltaUpperPct = D("DeltaUpper_pct"), DeltaLowerPct = D("DeltaLower_pct"),
            State = S("State", "Normal"), PersistenceCount = D("PersistenceCount").Select(x => double.IsNaN(x) ? 0 : (int)x).ToArray(),
            EventStartRow = Ev("EventStartTime"), EventEndRow = Ev("EventEndTime"), MeanZEvent = D("MeanZ_event"),
            DeltaX = D("DeltaX"), Roc = D("ROC"), RocMeanBaseline = D("ROC_MeanBaseline"), RocStdDev = D("ROC_StdDev"), RocZScore = D("ROC_ZScore"),
            AbnormalChangeFlag = F("AbnormalChangeFlag"), FrequencyCount = D("FrequencyCount"), MaterialChangeFlag = F("MaterialChangeFlag"),
            MaterialExtremeFlag = F("MaterialExtremeFlag"), ConfirmedShiftFlag = F("ConfirmedShiftFlag"),
            MaterialityScore = D("MaterialityScore"), TimeGapMin = D("TimeGap_min"),
        };
        if (v12)
        {
            var refv = rows.Select(r => Num(r.GetValueOrDefault(HistoryWriter.OutsideColumn)) is var x && !double.IsNaN(x) ? (double?)Math.Round(x, 4) : null).ToList();
            if (refv.Any(v => v is not null))
                table.Reference = new ReferenceSeries(info.GetValueOrDefault("OutsideColumn") is string oc && oc.Length > 0 ? oc : "Outside temperature", refv);
        }
        return new SavedRun
        {
            RunId = runId, Info = info, Parameters = ParseJson(info.GetValueOrDefault("ParametersJson")), Summary = ParseJson(info.GetValueOrDefault("SummaryJson")),
            Table = table, DayNight = rows.Select(r => r.GetValueOrDefault("Day/Night") is string s && s.Length > 0 ? s : null).ToList(),
        };
    }

    public async Task<int> GapCountAsync(int runId, DateOnly? start, DateOnly? end)
    {
        DateTime? a = start?.ToDateTime(TimeOnly.MinValue), b = end?.ToDateTime(TimeOnly.MinValue);
        var rows = await QueryAsync("SELECT COUNT(*) AS N FROM ta.TimeGap WHERE AnalysisRunId = ? " +
                                    "AND (? IS NULL OR AfterTime >= ?) AND (? IS NULL OR AfterTime < ?)", runId, a, a, b, b);
        return rows.Count > 0 ? (int)Num(rows[0]["N"]) : 0;
    }
}
