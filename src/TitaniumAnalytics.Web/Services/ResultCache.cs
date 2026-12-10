using TitaniumAnalytics.Core.Analysis;
using TitaniumAnalytics.Core.Engine;

namespace TitaniumAnalytics.Web.Services;

/// <summary>
/// Large "All sensors" results, one sensor at a time (Python: result_cache.py). A result with more rows than
/// [data] large_result_rows is kept here; the page gets every sensor's counts and the readings of one sensor,
/// and /api/analyze/view sends another sensor's readings when it is picked. The last 3 results are kept.
/// </summary>
public sealed class ResultCache
{
    public const int CacheSize = 3;

    public sealed class Entry
    {
        public required AnalysisTable Table { get; init; }
        public required AnalysisSummary Summary { get; init; }
        public required List<(int A, int B)> Blocks { get; init; }
        public required Dictionary<string, List<object?>> Extras { get; init; }
        public required List<string> Categories { get; init; }
        public GapsInfo? Gaps { get; init; }
        public required List<Dictionary<string, object?>> Removed { get; init; }
    }

    readonly LinkedList<(string Id, Entry Entry)> _items = new();
    readonly object _lock = new();

    public string Put(AnalysisRun run)
    {
        var table = run.Result.Table;
        var groups = run.Result.Summary.Groups ?? [];
        var blocks = new List<(int, int)>();
        int at = 0;
        foreach (var g in groups) { blocks.Add((at, at + g.RowCount)); at += g.RowCount; }
        if (at != table.Count) blocks = [(0, table.Count)];
        var entry = new Entry
        {
            Table = table, Summary = run.Result.Summary, Blocks = blocks,
            Extras = run.Series.Extras.Where(kv => kv.Value.Count == table.Count).ToDictionary(kv => kv.Key, kv => kv.Value),
            Categories = run.Series.Categories, Gaps = run.Gaps, Removed = run.RemovedRows,
        };
        string id = Guid.NewGuid().ToString("N");
        lock (_lock)
        {
            _items.AddLast((id, entry));
            while (_items.Count > CacheSize) _items.RemoveFirst();
        }
        return id;
    }

    public Entry? Get(string? id)
    {
        lock (_lock)
            for (var n = _items.First; n is not null; n = n.Next)
                if (n.Value.Id == id) { _items.Remove(n); _items.AddLast(n); return n.Value.Entry; }
        return null;
    }

    public void Clear() { lock (_lock) _items.Clear(); }

    /// <summary>One line per sensor for the "All sensors" table.</summary>
    public static List<Dictionary<string, object?>> Overview(Entry e)
    {
        var list = new List<Dictionary<string, object?>>();
        var groups = e.Summary.Groups ?? [];
        var series = e.Summary.Series ?? [];
        for (int k = 0; k < e.Blocks.Count; k++)
        {
            var (a, b) = e.Blocks[k];
            var g = k < groups.Count ? groups[k] : null;
            var s = g?.Summary;
            var ser = k < series.Count ? series[k] : null;
            list.Add(new()
            {
                ["index"] = k, ["group"] = ser?.Group is { Length: > 0 } sg ? sg : g?.Group ?? $"Series {k + 1}",
                ["sensor_id"] = ser?.SensorId ?? "", ["row_count"] = b - a, ["max_abs_zscore"] = s?.MaxAbsZScore,
                ["extreme_periods"] = s?.ExtremePeriods ?? 0, ["persistent_periods"] = s?.PersistentPeriods ?? 0,
                ["confirmed_shift_periods"] = s?.ConfirmedShiftPeriods ?? 0, ["material_extreme_periods"] = s?.MaterialExtremePeriods ?? 0,
                ["abnormal_change_periods"] = s?.AbnormalChangePeriods ?? 0, ["material_change_periods"] = s?.MaterialChangePeriods ?? 0,
                ["skipped_readings"] = s?.SkippedReadings ?? 0,
            });
        }
        return list;
    }

    static bool Matches(Dictionary<string, object?> row, string sensorId, string label)
    {
        var vals = row.Values.OfType<string>().ToHashSet();
        return sensorId.Length > 0 ? vals.Contains(sensorId) : vals.Contains(label);
    }

    /// <summary>(table, extras, summary, gaps, removed) of sensor k.</summary>
    public static (AnalysisTable Table, Dictionary<string, List<object?>> Extras, AnalysisSummary Summary, GapsInfo? Gaps,
                   List<Dictionary<string, object?>> Removed) ViewParts(Entry e, int k)
    {
        if (k < 0 || k >= e.Blocks.Count)
            throw new IndexOutOfRangeException($"There is no sensor number {k + 1} in this result ({e.Blocks.Count} sensors).");
        var (a, b) = e.Blocks[k];
        var table = e.Table.Slice(a, b - a);
        var extras = e.Extras.ToDictionary(kv => kv.Key, kv => kv.Value.GetRange(a, b - a));
        var groups = e.Summary.Groups ?? [];
        var series = e.Summary.Series ?? [];
        var g = k < groups.Count ? groups[k] : null;
        var ser = k < series.Count ? series[k] : null;
        var summary = (g?.Summary ?? e.Summary).Clone();
        summary.Groups = null;
        summary.Series = ser is null ? [] : [ser];
        string sid = ser?.SensorId ?? "", label = ser?.Group is { Length: > 0 } sg ? sg : g?.Group ?? "";
        var removed = e.Blocks.Count > 1 ? e.Removed.Where(r => Matches(r, sid, label)).ToList() : e.Removed;
        var gaps = e.Gaps;
        if (gaps is not null && e.Blocks.Count > 1)
        {
            var items = gaps.Items.Where(it => Matches(it, sid, label)).ToList();
            gaps = items.Count > 0 ? new GapsInfo
            {
                MinGapMinutes = gaps.MinGapMinutes, IntervalMinutes = gaps.IntervalMinutes, MeasuredOn = gaps.MeasuredOn,
                Columns = gaps.Columns, Items = items,
            } : null;
        }
        return (table, extras, summary, gaps, removed);
    }
}
