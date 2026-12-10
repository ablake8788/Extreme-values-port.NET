using TitaniumAnalytics.Core;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Reports;

/// <summary>
/// A results file the app exported (.xlsx sheet "Results", or .csv): the input of the AI results report.
/// Python: ai_report._read_results + results_facts.prepare + report_xlsx.normalize.
///   Raw      the columns as in the file (names trimmed), for the Data tab
///   Rows     rows of the file with a time and a value, in file order (report_xlsx.normalize)
///   Table    the same readings as an analysis table, time order within each site / sensor,
///            for the facts and the trends (results_facts.prepare sorts by time)
/// </summary>
public sealed class ResultsFile
{
    public required Frame Raw { get; init; }
    /// <summary>Row numbers of Raw that have a time and a value, in file order.</summary>
    public required int[] Rows { get; init; }
    public required DateTime[] Times { get; init; }
    public required AnalysisTable Table { get; init; }
    /// <summary>Day/Night of each Table row (the file's column), or null.</summary>
    public List<object?>? DayNight { get; init; }
    public string? ReferenceColumn { get; init; }
    /// <summary>frame_series on the readings: (label, rows of Rows that belong to it).</summary>
    public List<(string Label, int[] Members)> Series { get; init; } = [];

    static readonly string[] BoolCols = ["ExtremeFlag", "MaterialExtremeFlag", "ConfirmedShiftFlag", "AbnormalChangeFlag", "MaterialChangeFlag"];

    public Column? Col(string name) => Raw[name];

    /// <summary>The value of column name at reading k (k counts Rows), or null.</summary>
    public object? Get(string name, int k) => Raw[name] is { } c ? c.Values[Rows[k]] : null;

    public double Num(string name, int k) => Raw[name] is { } c ? Py.ToNumber(c.Values[Rows[k]]) : double.NaN;

    public bool Flag(string name, int k) => Raw[name] is { } c && IsTrue(c.Values[Rows[k]]);

    public string Text(string name, int k, string fallback)
    {
        var v = Get(name, k);
        return Py.IsBlank(v) ? fallback : Py.Str(v);
    }

    public DateTime? Time(string name, int k) => Raw[name] is { } c ? DateParser.ToDateTime(c.Values[Rows[k]]) : null;

    /// <summary>_bool: "true" / "1" / "yes" (any case, spaces ignored) or a real True.</summary>
    public static bool IsTrue(object? v) => v switch
    {
        bool b => b,
        null => false,
        double d => !double.IsNaN(d) && Py.FloatRepr(d) == "1.0",
        long l => l == 1,
        int i => i == 1,
        _ => Py.Str(v).Trim().ToLowerInvariant() is "true" or "1" or "yes",
    };

    public static ResultsFile Read(string path, string fileName)
    {
        Frame raw;
        if (fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase))
        {
            var names = TableReaders.ListSheets(path);
            raw = TableReaders.ReadXlsx(path, names.Contains("Results") ? "Results" : names.FirstOrDefault());
            // Excel keeps times as fractions of a day: round to the second
            if (raw["Timestamp"] is { } tc)
                tc.Values = tc.Values.Select(v => v is DateTime t ? (object?)new DateTime((t.Ticks + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond) : v).ToArray();
        }
        else raw = TableReaders.ReadCsv(path);
        foreach (var c in raw.Columns) c.Name = c.Name.Trim();
        return FromFrame(raw);
    }

    public static ResultsFile FromFrame(Frame raw)
    {
        if (!raw.Has("Timestamp") || !raw.Has("Value"))
            throw new Core.Facts.ResultsFacts.FactsException("The results file needs 'Timestamp' and 'Value' columns (export it from the app).");
        var tcol = raw["Timestamp"]!;
        var vcol = raw["Value"]!;
        var rows = new List<int>();
        var times = new List<DateTime>();
        for (int i = 0; i < raw.RowCount; i++)
        {
            if (DateParser.ToDateTime(tcol.Values[i]) is not { } t || double.IsNaN(Py.ToNumber(vcol.Values[i]))) continue;
            rows.Add(i);
            times.Add(t);
        }

        // frame_series: one entry per site (or per SensorID without a Site column), in order of first appearance
        var site = raw.Columns.FirstOrDefault(c => Py.Norm(c.Name) is "site" or "sitename");
        var sid = raw.Columns.FirstOrDefault(c => DataLoader.IdNames.Contains(Py.Norm(c.Name)));
        var keyCol = site ?? sid;
        var series = new List<(string, int[])>();
        var keyOf = new string[rows.Count];
        if (keyCol is not null && rows.Count > 0)
        {
            for (int k = 0; k < rows.Count; k++) keyOf[k] = Py.IsBlank(keyCol.Values[rows[k]]) ? "" : Py.Str(keyCol.Values[rows[k]]).Trim();
            var order = keyOf.Where(x => x.Length > 0).Distinct().ToList();
            if (order.Count > 0 && !(keyCol == sid && order.Count > ReportCharts.SeriesColors.Length * 2))
                foreach (var key in order)
                {
                    var members = Enumerable.Range(0, rows.Count).Where(k => keyOf[k] == key).ToArray();
                    string label = key;
                    if (site is not null && sid is not null)
                    {
                        var ids = members.Select(k => sid.Values[rows[k]]).Where(v => !Py.IsBlank(v)).Select(v => Py.Str(v).Trim()).Distinct().ToList();
                        label = ids.Count == 1 ? $"{key} · SensorID {ids[0]}" : ids.Count > 1 ? $"{key} · {ids.Count} sensor IDs" : key;
                    }
                    else if (keyCol == sid) label = $"SensorID {key}";
                    series.Add((label, members));
                }
        }

        // the analysis table: site by site (time order inside each), so its series blocks follow SeriesGroups
        var blocks = series.Count > 1 ? series.Select(s => s.Item2).ToList() : [Enumerable.Range(0, rows.Count).ToArray()];
        var order2 = blocks.SelectMany(b => b.OrderBy(k => times[k])).ToArray();     // OrderBy is stable
        var refCol = raw.Columns.FirstOrDefault(c => DataLoader.IsReferenceName(c.Name) && c.Values.Count(v => !double.IsNaN(Py.ToNumber(v))) >= 2);
        var dn = raw["Day/Night"];
        int n = order2.Length;
        double Num(string name, int k) => raw[name] is { } c ? Py.ToNumber(c.Values[rows[k]]) : double.NaN;
        bool Fl(string name, int k) => raw[name] is { } c && IsTrue(c.Values[rows[k]]);
        double[] Nums(string name) => order2.Select(k => Num(name, k)).ToArray();
        bool[] Flags(string name) => order2.Select(k => Fl(name, k)).ToArray();
        string[] Texts(string name, string fallback) => order2.Select(k => raw[name] is { } c && !Py.IsBlank(c.Values[rows[k]]) ? Py.Str(c.Values[rows[k]]) : fallback).ToArray();
        var timeOfRow = order2.Select(k => (DateTime?)times[k]).ToArray();
        // event start / end: the row (in this table) with that time inside the same block
        int[] EventRows(string name)
        {
            var outRows = new int[n];
            int pos = 0;
            foreach (var b in blocks)
            {
                var local = new Dictionary<DateTime, int>();
                for (int j = 0; j < b.Length; j++) local.TryAdd(timeOfRow[pos + j]!.Value, pos + j);
                for (int j = 0; j < b.Length; j++)
                {
                    var t = raw[name] is { } c ? DateParser.ToDateTime(c.Values[rows[order2[pos + j]]]) : null;
                    outRows[pos + j] = t is { } tt && local.TryGetValue(tt, out var r) ? r : -1;
                }
                pos += b.Length;
            }
            return outRows;
        }
        var table = new AnalysisTable
        {
            Timestamp = TimeAxis.FromTimes(timeOfRow),
            Value = Nums("Value"), MovingAverage = Nums("MovingAverage"), RollingStdDev = Nums("RollingStdDev"),
            UpperLimit = Nums("UpperLimit"), LowerLimit = Nums("LowerLimit"), ZScore = Nums("ZScore"),
            ExtremeFlag = Flags("ExtremeFlag"), ExtremeDirection = Texts("ExtremeDirection", "none"),
            DeltaUpper = Nums("DeltaUpper"), DeltaLower = Nums("DeltaLower"), DeltaUpperPct = Nums("DeltaUpper_pct"), DeltaLowerPct = Nums("DeltaLower_pct"),
            State = Texts("State", "Normal"), PersistenceCount = Nums("PersistenceCount").Select(x => double.IsNaN(x) ? 0 : (int)x).ToArray(),
            EventStartRow = EventRows("EventStartTime"), EventEndRow = EventRows("EventEndTime"),
            MeanZEvent = Nums("MeanZ_event"), DeltaX = Nums("DeltaX"), Roc = Nums("ROC"), RocMeanBaseline = Nums("ROC_MeanBaseline"),
            RocStdDev = Nums("ROC_StdDev"), RocZScore = Nums("ROC_ZScore"), AbnormalChangeFlag = Flags("AbnormalChangeFlag"),
            FrequencyCount = Nums("FrequencyCount"), MaterialChangeFlag = Flags("MaterialChangeFlag"),
            MaterialExtremeFlag = Flags("MaterialExtremeFlag"), ConfirmedShiftFlag = Flags("ConfirmedShiftFlag"),
            MaterialityScore = Nums("MaterialityScore"), TimeGapMin = Nums("TimeGap_min"),
        };
        if (refCol is not null)
            table.Reference = new ReferenceSeries(refCol.Name, order2.Select(k => Py.ToNumber(refCol.Values[rows[k]])).Select(x => double.IsNaN(x) ? (double?)null : x).ToList());
        if (series.Count > 1)
            table.SeriesGroups = series.Select(s =>
            {
                string group = s.Item1.Split(" · ")[0], sensor = s.Item1.Contains(" · ") ? s.Item1[(s.Item1.IndexOf(" · ") + 3)..] : "";
                if (sensor.StartsWith("SensorID ")) sensor = sensor[9..];
                if (s.Item1.StartsWith("SensorID ") && keyCol == sid) { group = ""; sensor = s.Item1[9..]; }
                return new SeriesInfo { Group = group, SensorId = sensor, RowCount = s.Item2.Length, ExtremePeriods = s.Item2.Count(k => Fl("ExtremeFlag", k)) };
            }).ToList();
        return new ResultsFile
        {
            Raw = raw, Rows = rows.ToArray(), Times = times.ToArray(), Table = table,
            DayNight = dn is null ? null : order2.Select(k => Py.IsBlank(dn.Values[rows[k]]) ? null : (object?)Py.Str(dn.Values[rows[k]])).ToList(),
            ReferenceColumn = refCol?.Name, Series = series,
        };
    }
}
