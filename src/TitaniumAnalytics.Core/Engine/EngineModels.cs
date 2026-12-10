using System.Text.Json.Serialization;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Engine;

/// <summary>Extreme channel settings (Python: ExtremeParams).</summary>
public sealed record ExtremeParams
{
    /// <summary>bollinger | ewma | percentile | iqr | mad | sametime</summary>
    public string BaselineMethod { get; init; } = "bollinger";
    public int Window { get; init; } = 20;
    public double EwmaAlpha { get; init; } = 0.3;
    public double KE { get; init; } = 2.0;
    public double KP { get; init; } = 1.0;
    public int NP { get; init; } = 3;
    public int NM { get; init; } = 7;
    public double KM { get; init; } = 1.2;
    public int NExit { get; init; } = 1;
    public double PercentileP { get; init; } = 0.01;
    public double KIqr { get; init; } = 1.5;
    public double MaxGapMinutes { get; init; } = 30.0;
    public int SameTimeWeeks { get; init; } = 4;
    public double SameTimeSpreadDays { get; init; } = 7.0;

    public static readonly string[] Methods = ["bollinger", "ewma", "percentile", "iqr", "mad", "sametime"];
}

/// <summary>Change / rate-of-change channel settings (Python: ChangeParams).</summary>
public sealed record ChangeParams
{
    public int RocWindow { get; init; } = 1;
    public int RocBaselineWindow { get; init; } = 20;
    public double RocK { get; init; } = 2.0;
    public int FrequencyWindow { get; init; } = 10;
    public int FrequencyMinCount { get; init; } = 2;
}

/// <summary>Materiality score weights (Python: MaterialityWeights).</summary>
public sealed record MaterialityWeights
{
    public double WMagnitude { get; init; } = 0.4;
    public double WDuration { get; init; } = 0.4;
    public double WFrequency { get; init; } = 0.2;
}

/// <summary>
/// The time of each reading: real date-times (local time, may hold missing values) or, when the
/// file has no time column, the row numbers 1..n (Python: pd.Series(range(1, n + 1))).
/// </summary>
public sealed class TimeAxis
{
    public DateTime?[]? Times { get; }
    public double[]? Numbers { get; }
    public string[]? Labels { get; }

    TimeAxis(DateTime?[]? times, double[]? numbers, string[]? labels) { Times = times; Numbers = numbers; Labels = labels; }

    public static TimeAxis FromTimes(DateTime?[] t) => new(t, null, null);
    public static TimeAxis FromNumbers(double[] n) => new(null, n, null);
    public static TimeAxis FromLabels(string[] l) => new(null, null, l);
    public static TimeAxis RowNumbers(int n) => FromNumbers(Enumerable.Range(1, n).Select(i => (double)i).ToArray());

    public int Length => Times?.Length ?? Numbers?.Length ?? Labels!.Length;
    public bool IsDateTime => Times is not null;

    /// <summary>str() of reading i, or null for a missing time (NaT).</summary>
    public string? Text(int i)
    {
        if (Times is not null) return Times[i] is { } t ? Py.TimestampStr(t) : null;
        if (Numbers is not null)
        {
            double v = Numbers[i];
            return double.IsNaN(v) ? null : v == Math.Floor(v) && Math.Abs(v) < 1e15
                ? ((long)v).ToString(System.Globalization.CultureInfo.InvariantCulture) : Py.FloatRepr(v);
        }
        return Labels![i];
    }

    public TimeAxis Take(IReadOnlyList<int> rows)
    {
        if (Times is not null) return FromTimes(rows.Select(i => Times[i]).ToArray());
        if (Numbers is not null) return FromNumbers(rows.Select(i => Numbers[i]).ToArray());
        return FromLabels(rows.Select(i => Labels![i]).ToArray());
    }

    public TimeAxis Slice(int start, int count) => Take(Enumerable.Range(start, count).ToArray());

    /// <summary>pd.to_datetime(index, errors="coerce") for the time-gap and same-time logic.</summary>
    public DateTime?[]? AsDateTimes()
    {
        if (Times is not null) return Times;
        if (Numbers is not null) return null;                   // numeric index: no time column
        var parsed = Labels!.Select(l => DateParser.TryParse(l, out var t) ? t : (DateTime?)null).ToArray();
        return parsed.All(p => p is null) ? null : parsed;
    }
}

/// <summary>One analysed reading's results (the columns of Python's results table).</summary>
public sealed class AnalysisTable
{
    public static readonly string[] ColumnOrder =
    [
        "Timestamp", "Value", "MovingAverage", "RollingStdDev", "UpperLimit", "LowerLimit", "ZScore", "ExtremeFlag",
        "ExtremeDirection", "DeltaUpper", "DeltaLower", "DeltaUpper_pct", "DeltaLower_pct", "State", "PersistenceCount",
        "EventStartTime", "EventEndTime", "MeanZ_event", "DeltaX", "ROC", "ROC_MeanBaseline", "ROC_StdDev", "ROC_ZScore",
        "AbnormalChangeFlag", "FrequencyCount", "MaterialExtremeFlag", "ConfirmedShiftFlag", "MaterialChangeFlag",
        "MaterialityScore", "TimeGap_min",
    ];

    public int Count => Value.Length;
    public required TimeAxis Timestamp { get; init; }
    public required double[] Value { get; init; }
    public required double[] MovingAverage { get; init; }
    public required double[] RollingStdDev { get; init; }
    public required double[] UpperLimit { get; init; }
    public required double[] LowerLimit { get; init; }
    public required double[] ZScore { get; init; }
    public required bool[] ExtremeFlag { get; init; }
    public required string[] ExtremeDirection { get; init; }
    public required double[] DeltaUpper { get; init; }
    public required double[] DeltaLower { get; init; }
    public required double[] DeltaUpperPct { get; init; }
    public required double[] DeltaLowerPct { get; init; }
    public required string[] State { get; init; }
    public required int[] PersistenceCount { get; init; }
    /// <summary>Row (in this table) where the current event started, -1 = none.</summary>
    public required int[] EventStartRow { get; init; }
    /// <summary>Row where the event that started on this row ended, -1 = none.</summary>
    public required int[] EventEndRow { get; init; }
    public required double[] MeanZEvent { get; init; }
    public required double[] DeltaX { get; init; }
    public required double[] Roc { get; init; }
    public required double[] RocMeanBaseline { get; init; }
    public required double[] RocStdDev { get; init; }
    public required double[] RocZScore { get; init; }
    public required bool[] AbnormalChangeFlag { get; init; }
    public required double[] FrequencyCount { get; init; }
    public required bool[] MaterialChangeFlag { get; init; }
    public required bool[] MaterialExtremeFlag { get; init; }
    public required bool[] ConfirmedShiftFlag { get; init; }
    public required double[] MaterialityScore { get; init; }
    public required double[] TimeGapMin { get; init; }

    /// <summary>Outside temperature at each row (when the file has one), for charts and facts.</summary>
    public ReferenceSeries? Reference { get; set; }
    /// <summary>Which site / sensor each block of rows is ("All sites" results).</summary>
    public List<SeriesInfo>? SeriesGroups { get; set; }

    public string? EventStartText(int i) => EventStartRow[i] >= 0 ? Timestamp.Text(EventStartRow[i]) : null;
    public string? EventEndText(int i) => EventEndRow[i] >= 0 ? Timestamp.Text(EventEndRow[i]) : null;

    /// <summary>Value of column <paramref name="name"/> at row i as a JSON-ready object (NaN / inf -> null).</summary>
    public object? Cell(string name, int i)
    {
        static object? N(double v) => double.IsFinite(v) ? v : null;
        return name switch
        {
            "Timestamp" => Timestamp.Text(i),
            "Value" => N(Value[i]),
            "MovingAverage" => N(MovingAverage[i]),
            "RollingStdDev" => N(RollingStdDev[i]),
            "UpperLimit" => N(UpperLimit[i]),
            "LowerLimit" => N(LowerLimit[i]),
            "ZScore" => N(ZScore[i]),
            "ExtremeFlag" => ExtremeFlag[i],
            "ExtremeDirection" => ExtremeDirection[i],
            "DeltaUpper" => N(DeltaUpper[i]),
            "DeltaLower" => N(DeltaLower[i]),
            "DeltaUpper_pct" => N(DeltaUpperPct[i]),
            "DeltaLower_pct" => N(DeltaLowerPct[i]),
            "State" => State[i],
            "PersistenceCount" => PersistenceCount[i],
            "EventStartTime" => EventStartText(i),
            "EventEndTime" => EventEndText(i),
            "MeanZ_event" => N(MeanZEvent[i]),
            "DeltaX" => N(DeltaX[i]),
            "ROC" => N(Roc[i]),
            "ROC_MeanBaseline" => N(RocMeanBaseline[i]),
            "ROC_StdDev" => N(RocStdDev[i]),
            "ROC_ZScore" => N(RocZScore[i]),
            "AbnormalChangeFlag" => AbnormalChangeFlag[i],
            "FrequencyCount" => N(FrequencyCount[i]),
            "MaterialChangeFlag" => MaterialChangeFlag[i],
            "MaterialExtremeFlag" => MaterialExtremeFlag[i],
            "ConfirmedShiftFlag" => ConfirmedShiftFlag[i],
            "MaterialityScore" => N(MaterialityScore[i]),
            "TimeGap_min" => N(TimeGapMin[i]),
            _ => throw new ArgumentException($"Unknown column {name}"),
        };
    }

    /// <summary>Rows [start, start + count) as a new table (event rows re-based).</summary>
    public AnalysisTable Slice(int start, int count)
    {
        T[] S<T>(T[] a) => a.AsSpan(start, count).ToArray();
        int[] Rebase(int[] a) => S(a).Select(r => r < 0 ? -1 : r - start).ToArray();
        return new AnalysisTable
        {
            Timestamp = Timestamp.Slice(start, count), Value = S(Value), MovingAverage = S(MovingAverage),
            RollingStdDev = S(RollingStdDev), UpperLimit = S(UpperLimit), LowerLimit = S(LowerLimit), ZScore = S(ZScore),
            ExtremeFlag = S(ExtremeFlag), ExtremeDirection = S(ExtremeDirection), DeltaUpper = S(DeltaUpper),
            DeltaLower = S(DeltaLower), DeltaUpperPct = S(DeltaUpperPct), DeltaLowerPct = S(DeltaLowerPct),
            State = S(State), PersistenceCount = S(PersistenceCount), EventStartRow = Rebase(EventStartRow),
            EventEndRow = Rebase(EventEndRow), MeanZEvent = S(MeanZEvent), DeltaX = S(DeltaX), Roc = S(Roc),
            RocMeanBaseline = S(RocMeanBaseline), RocStdDev = S(RocStdDev), RocZScore = S(RocZScore),
            AbnormalChangeFlag = S(AbnormalChangeFlag), FrequencyCount = S(FrequencyCount),
            MaterialChangeFlag = S(MaterialChangeFlag), MaterialExtremeFlag = S(MaterialExtremeFlag),
            ConfirmedShiftFlag = S(ConfirmedShiftFlag), MaterialityScore = S(MaterialityScore), TimeGapMin = S(TimeGapMin),
            Reference = Reference is null ? null : new ReferenceSeries(Reference.Label, Reference.Values.Skip(start).Take(count).ToList()),
        };
    }

    /// <summary>Joins tables of several sites one after the other.</summary>
    public static AnalysisTable Concat(IReadOnlyList<AnalysisTable> parts)
    {
        if (parts.Count == 1) return parts[0];
        T[] C<T>(Func<AnalysisTable, T[]> f) => parts.SelectMany(f).ToArray();
        var offsets = new int[parts.Count];
        for (int k = 1; k < parts.Count; k++) offsets[k] = offsets[k - 1] + parts[k - 1].Count;
        int[] Shift(Func<AnalysisTable, int[]> f) =>
            parts.SelectMany((p, k) => f(p).Select(r => r < 0 ? -1 : r + offsets[k])).ToArray();
        var t0 = parts[0].Timestamp;
        TimeAxis ts = t0.Times is not null ? TimeAxis.FromTimes(C(p => p.Timestamp.Times!))
            : t0.Numbers is not null ? TimeAxis.FromNumbers(C(p => p.Timestamp.Numbers!))
            : TimeAxis.FromLabels(C(p => p.Timestamp.Labels!));
        return new AnalysisTable
        {
            Timestamp = ts, Value = C(p => p.Value), MovingAverage = C(p => p.MovingAverage),
            RollingStdDev = C(p => p.RollingStdDev), UpperLimit = C(p => p.UpperLimit), LowerLimit = C(p => p.LowerLimit),
            ZScore = C(p => p.ZScore), ExtremeFlag = C(p => p.ExtremeFlag), ExtremeDirection = C(p => p.ExtremeDirection),
            DeltaUpper = C(p => p.DeltaUpper), DeltaLower = C(p => p.DeltaLower), DeltaUpperPct = C(p => p.DeltaUpperPct),
            DeltaLowerPct = C(p => p.DeltaLowerPct), State = C(p => p.State), PersistenceCount = C(p => p.PersistenceCount),
            EventStartRow = Shift(p => p.EventStartRow), EventEndRow = Shift(p => p.EventEndRow),
            MeanZEvent = C(p => p.MeanZEvent), DeltaX = C(p => p.DeltaX), Roc = C(p => p.Roc),
            RocMeanBaseline = C(p => p.RocMeanBaseline), RocStdDev = C(p => p.RocStdDev), RocZScore = C(p => p.RocZScore),
            AbnormalChangeFlag = C(p => p.AbnormalChangeFlag), FrequencyCount = C(p => p.FrequencyCount),
            MaterialChangeFlag = C(p => p.MaterialChangeFlag), MaterialExtremeFlag = C(p => p.MaterialExtremeFlag),
            ConfirmedShiftFlag = C(p => p.ConfirmedShiftFlag), MaterialityScore = C(p => p.MaterialityScore),
            TimeGapMin = C(p => p.TimeGapMin),
        };
    }
}

public sealed record ReferenceSeries(string Label, List<double?> Values);

/// <summary>One site / sensor block of an analysis (summary["series"]).</summary>
public sealed class SeriesInfo
{
    [JsonPropertyName("group")] public string Group { get; set; } = "";
    [JsonPropertyName("sensor_id")] public string SensorId { get; set; } = "";
    [JsonPropertyName("row_count")] public int RowCount { get; set; }
    [JsonPropertyName("extreme_periods")] public int ExtremePeriods { get; set; }
}

/// <summary>Counts of one analysis (Python: result.summary).</summary>
public sealed class AnalysisSummary
{
    [JsonPropertyName("row_count")] public int RowCount { get; set; }
    [JsonPropertyName("readings_in_file")] public int ReadingsInFile { get; set; }
    [JsonPropertyName("baseline_method")] public string BaselineMethod { get; set; } = "";
    [JsonPropertyName("extreme_periods")] public int ExtremePeriods { get; set; }
    [JsonPropertyName("persistent_periods")] public int PersistentPeriods { get; set; }
    [JsonPropertyName("confirmed_shift_periods")] public int ConfirmedShiftPeriods { get; set; }
    [JsonPropertyName("material_extreme_periods")] public int MaterialExtremePeriods { get; set; }
    [JsonPropertyName("abnormal_change_periods")] public int AbnormalChangePeriods { get; set; }
    [JsonPropertyName("material_change_periods")] public int MaterialChangePeriods { get; set; }
    [JsonPropertyName("max_gap_minutes")] public double MaxGapMinutes { get; set; }
    [JsonPropertyName("skipped_readings")] public int SkippedReadings { get; set; }
    [JsonPropertyName("max_gap_note")] public string MaxGapNote { get; set; } = "";
    [JsonPropertyName("max_abs_zscore")] public double? MaxAbsZScore { get; set; }
    [JsonPropertyName("groups"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<GroupSummary>? Groups { get; set; }
    [JsonPropertyName("series"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SeriesInfo>? Series { get; set; }

    public AnalysisSummary Clone()
    {
        var c = (AnalysisSummary)MemberwiseClone();
        c.Groups = Groups?.Select(g => g with { Summary = g.Summary.Clone() }).ToList();
        c.Series = Series?.Select(s => new SeriesInfo { Group = s.Group, SensorId = s.SensorId, RowCount = s.RowCount, ExtremePeriods = s.ExtremePeriods }).ToList();
        return c;
    }
}

public sealed record GroupSummary
{
    [JsonPropertyName("group")] public string Group { get; init; } = "";
    [JsonPropertyName("readings")] public int Readings { get; init; }
    [JsonPropertyName("row_count")] public int RowCount { get; init; }
    [JsonPropertyName("extreme_periods")] public int ExtremePeriods { get; init; }
    [JsonPropertyName("sensor_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SensorId { get; set; }
    [JsonPropertyName("summary")] public AnalysisSummary Summary { get; init; } = new();
}

/// <summary>Python: AnalysisResult(table, summary, keep, gap_minutes).</summary>
public sealed class AnalysisResult
{
    public required AnalysisTable Table { get; init; }
    public required AnalysisSummary Summary { get; init; }
    /// <summary>False = removed by Max time gap (positions in the input).</summary>
    public required bool[] Keep { get; init; }
    /// <summary>Minutes since the previous reading in the file (input positions).</summary>
    public required double[] GapMinutes { get; init; }
}
