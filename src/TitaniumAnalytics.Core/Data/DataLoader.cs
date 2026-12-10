using System.Globalization;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Data;

/// <summary>{"value", "count"} of a step 2 dropdown.</summary>
public sealed record GroupValue(string value, int count);
/// <summary>{"column", "values"} of a step 2 dropdown.</summary>
public sealed record GroupColumn(string column, List<GroupValue> values);
/// <summary>A combination of the group columns that occurs in the file.</summary>
public sealed record GroupCombo(Dictionary<string, string> values, int count);

/// <summary>Per-reading details of an extracted series (Python: last_meta()).</summary>
public sealed class SeriesMeta
{
    public List<int>? SourceRows { get; set; }
    public List<double>? UtcSeconds { get; set; }
    /// <summary>The file's other columns (Time, Timezone, Day/Night ...) for each reading.</summary>
    public Dictionary<string, List<object?>> Context { get; set; } = [];
}

/// <summary>
/// Result of extract_series: the readings plus what Python kept in request context variables
/// (listing extras, category columns, "All sites" groups and per-reading meta).
/// </summary>
public sealed class ExtractedSeries
{
    public required TimeAxis Timestamps { get; init; }
    public required double[] Values { get; init; }
    /// <summary>"All sites": the group of each reading, else null.</summary>
    public List<string>? Groups { get; init; }
    /// <summary>{column: values} aligned with the readings (Site, SensorID, Day/Night, outside temperature).</summary>
    public Dictionary<string, List<object?>> Extras { get; set; } = [];
    public List<string> Categories { get; init; } = [];
    public SeriesMeta Meta { get; init; } = new();

    /// <summary>True UTC time of each reading (from an epoch column), or null.</summary>
    public DateTime?[]? GapTimes => Meta.UtcSeconds is { } s
        ? s.Select(x => (DateTime?)DateTime.UnixEpoch.AddTicks((long)Math.Round(x * TimeSpan.TicksPerSecond))).ToArray()
        : null;
}

/// <summary>
/// Port of data_loader.py: reads an uploaded CSV / XLSX into columns the engine can use.
/// Supports a simple layout (header row, then data) and the sensor-export layout
/// (Date | Time | Timezone | Timestamp (UTC) | Day/Night | AHU 1 (channel 0) with a units row):
/// removes the units row and adds the unit to the measurement names, builds DateTime from
/// Date + Time, orders rows by the UTC epoch column, converts text numbers.
/// </summary>
public static class DataLoader
{
    public const string DateTimeCol = "DateTime";
    public const string All = "__all__";
    public const int MaxCategoryValues = 12;
    public const int MaxGroupValues = 500;
    public const int MaxIdChoices = 50;
    public const string ReferenceColor = "#ff1a1a";

    static readonly HashSet<string> DateNames = ["date", "day", "reading date"];
    static readonly HashSet<string> TimeNames = ["time", "time of day", "reading time"];
    static readonly string[] EpochHints = ["utc", "epoch", "unix"];
    static readonly HashSet<string> EpochUnits = ["seconds", "second", "s", "sec", "ms", "milliseconds"];

    public static readonly string[] PrimaryNames = ["site", "sitename", "sensorcategory", "sensorname"];
    public static readonly string[] GroupNames = [.. PrimaryNames, "customer", "customername", "address", "sensorlocation", "location"];
    public static readonly string[] IdNames = ["sensorid", "readingid", "deviceid", "pointid", "recordid"];
    static readonly string[] PickIdNames = ["sensorid", "networkid"];

    // ------------------------------------------------------------------ names
    public static bool IsReferenceName(string name)
    {
        string n = Py.Norm(name);
        return ((n.StartsWith("outside") || n.StartsWith("outdoor")) && n.Contains("temp"))
               || n.StartsWith("oat") || n.StartsWith("outsideairtemp") || n.StartsWith("outdoorairtemp");
    }

    /// <summary>The outside temperature column of the file (numeric, not the analysed column), or null.</summary>
    public static string? ReferenceColumn(Frame df, string valueCol) =>
        df.Columns.FirstOrDefault(c => c.Name != valueCol && IsReferenceName(c.Name) && c.IsNumeric
                                       && c.Values.Any(v => !Py.IsBlank(v)))?.Name;

    static bool SensorIdColumn(Column c)
    {
        if (!PickIdNames.Contains(Py.Norm(c.Name))) return false;
        var vals = c.NonBlankText().Where(v => v != "").ToList();
        int n = vals.Distinct().Count();
        return n >= 1 && n <= MaxIdChoices && n * 2 <= vals.Count;
    }

    /// <summary>Columns that split the file into series (Site, SensorCategory, SensorID ...), in file order.</summary>
    public static List<string> GroupColumns(Frame df) =>
        df.Columns.Where(c =>
            (GroupNames.Contains(Py.Norm(c.Name)) && !c.IsNumeric
             && c.NonBlankText().Distinct().Count() is >= 1 and <= MaxGroupValues)
            || SensorIdColumn(c)).Select(c => c.Name).ToList();

    /// <summary>Group columns + ID columns (SensorID ...): shown in the listing and exports.</summary>
    public static List<string> InfoColumns(Frame df)
    {
        var groups = GroupColumns(df);
        return df.Columns.Where(c => groups.Contains(c.Name) || IdNames.Contains(Py.Norm(c.Name))).Select(c => c.Name).ToList();
    }

    public static List<GroupColumn> GroupValues(Frame df)
    {
        var outList = new List<GroupColumn>();
        foreach (var name in GroupColumns(df))
        {
            var vals = df[name]!.NonBlankText().ToList();
            var counts = vals.GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());
            var order = vals.Distinct().ToList();
            outList.Add(new GroupColumn(name, order.Select(v => new GroupValue(v, counts[v])).ToList()));
        }
        return outList;
    }

    public static List<GroupCombo> GroupCombos(Frame df)
    {
        var cols = GroupColumns(df);
        if (cols.Count == 0) return [];
        var keys = new List<string[]>();
        for (int i = 0; i < df.RowCount; i++)
            keys.Add(cols.Select(c => Py.Str(df[c]!.Values[i]).Trim()).ToArray());
        var counts = new Dictionary<string, (string[] Key, int Count)>();
        var order = new List<string>();
        foreach (var k in keys)
        {
            string s = string.Join("\u001f", k);
            if (counts.TryGetValue(s, out var e)) counts[s] = (e.Key, e.Count + 1);
            else { counts[s] = (k, 1); order.Add(s); }
        }
        return order.Select(s =>
        {
            var (key, count) = counts[s];
            return new GroupCombo(cols.Select((c, i) => (c, key[i])).ToDictionary(x => x.c, x => x.Item2), count);
        }).ToList();
    }

    static bool IsAllValue(string? v) => v is null || v.Trim() is "" or "All" or All;

    /// <summary>Rows matching {column: value} (blank / "All" = any); null when no filter applies.</summary>
    static bool[]? FilterMask(Frame df, IReadOnlyDictionary<string, string?>? filters)
    {
        if (filters is null) return null;
        bool[]? mask = null;
        foreach (var (col, want) in filters)
        {
            var c = df[col];
            if (c is null || IsAllValue(want)) continue;
            string w = want!.Trim();
            var m = c.Values.Select(v => Py.Str(v).Trim() == w).ToArray();
            mask = mask is null ? m : mask.Zip(m, (a, b) => a && b).ToArray();
        }
        return mask;
    }

    public static string FilterLabel(IReadOnlyDictionary<string, string?>? filters) =>
        filters is null ? "" : string.Join(", ", filters.Where(kv => !(kv.Value is null or "" or "All" or All))
                                                       .Select(kv => $"{kv.Key} = {kv.Value}"));

    static List<string> AllColumns(Frame df, IReadOnlyDictionary<string, string?>? filters)
    {
        if (filters is null) return [];
        var groups = GroupColumns(df);
        return filters.Where(kv => kv.Value == All && df.Has(kv.Key) && groups.Contains(kv.Key)
                                   && df[kv.Key]!.NonBlankText().Distinct().Count() > 1)
                      .Select(kv => kv.Key).ToList();
    }

    static List<string> KeyColumns(Frame df, IReadOnlyList<int> rows, List<string> allCols)
    {
        var key = allCols.Where(c => PrimaryNames.Contains(Py.Norm(c))).ToList();
        var extra = allCols.Where(c => !key.Contains(c)).ToList();
        int N(List<string> cols) => cols.Count == 0 ? 1
            : rows.Select(r => string.Join("\u001f", cols.Select(c => Py.Str(df[c]!.Values[r])))).Distinct().Count();
        var added = new List<string>();
        foreach (var c in extra)
            if (N([.. key, .. added, c]) > N([.. key, .. added])) added.Add(c);
        if (added.Count == 0) return key;
        var site = df.Names.Where(c => (Py.Norm(c) is "site" or "sitename") && !key.Contains(c)).ToList();
        return [.. site, .. key, .. added];
    }

    /// <summary>Text columns with 2 to 12 repeating values, such as Day/Night.</summary>
    public static List<string> CategoryColumns(Frame df)
    {
        var cols = new List<string>();
        foreach (var c in df.Columns)
        {
            if (c.Name == DateTimeCol || c.IsNumeric || c.IsDateTime) continue;
            string low = c.Name.Trim().ToLowerInvariant();
            if (DateNames.Contains(low) || TimeNames.Contains(low)) continue;
            var vals = c.Values.Where(v => !Py.IsBlank(v)).ToList();
            if (vals.Count == 0 || !vals.All(v => v is string)) continue;
            var sample = vals.Take(50).ToList();
            if (sample.Count(LooksLikeValue) / (double)sample.Count > 0.5) continue;
            int n = vals.Select(v => ((string)v!).Trim()).Distinct().Count();
            if (n >= 2 && n <= MaxCategoryValues && n < vals.Count) cols.Add(c.Name);
        }
        return cols;
    }

    // ------------------------------------------------------------------ reading (cached)
    sealed record CacheKey(string Path, string Sheet, long Size, DateTime Modified);
    static readonly LinkedList<(CacheKey Key, Frame Frame)> ReadCache = new();
    static readonly object ReadLock = new();
    public const int ReadCacheSize = 4;

    static CacheKey? KeyFor(string path, string sheet)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? new CacheKey(fi.FullName, sheet, fi.Length, fi.LastWriteTimeUtc) : null;
        }
        catch (IOException) { return null; }
    }

    static Frame Cached(string path, string sheet, Func<Frame> loader)
    {
        var key = KeyFor(path, sheet);
        if (key is not null)
            lock (ReadLock)
                for (var node = ReadCache.First; node is not null; node = node.Next)
                    if (node.Value.Key == key)
                    {
                        ReadCache.Remove(node); ReadCache.AddLast(node);
                        return node.Value.Frame.Clone();
                    }
        var df = loader();
        if (key is not null)
            lock (ReadLock)
            {
                ReadCache.AddLast((key, df));
                while (ReadCache.Count > ReadCacheSize) ReadCache.RemoveFirst();
            }
        return df.Clone();
    }

    public static void ClearReadCache() { lock (ReadLock) ReadCache.Clear(); }

    static bool IsExcel(string path) => path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
                                        || path.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase);

    public static Frame ReadTable(string path) => Cached(path, "", () =>
    {
        Frame raw;
        try
        {
            if (IsExcel(path)) raw = TableReaders.ReadXlsx(path);
            else if (path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) raw = TableReaders.ReadCsv(path);
            else throw new DataLoadException("Unsupported file type. Use .csv, .xlsx, or .xlsm.");
        }
        catch (DataLoadException) { throw; }
        catch (Exception ex) { throw new DataLoadException($"Could not read file: {ex.Message}"); }
        return NormalizeLayout(raw);
    });

    public static Frame ReadSheet(string path, string sheetName)
    {
        List<string> sheets;
        try { sheets = ListSheets(path); } catch (DataLoadException) { sheets = []; }
        if (sheets.Count > 0 && sheetName == sheets[0]) return ReadTable(path);
        return Cached(path, "sheet:" + sheetName, () =>
        {
            Frame raw;
            try { raw = TableReaders.ReadXlsx(path, sheetName); }
            catch (Exception ex) { throw new DataLoadException($"Could not read sheet '{sheetName}': {ex.Message}"); }
            return NormalizeLayout(raw);
        });
    }

    /// <summary>read_sheet when a sheet is given, else read_table.</summary>
    public static Frame Read(string path, string? sheet) => string.IsNullOrEmpty(sheet) ? ReadTable(path) : ReadSheet(path, sheet);

    public static List<string> ListSheets(string path) => IsExcel(path) ? TableReaders.ListSheets(path) : [];

    public static List<string> ColumnNames(Frame df) => df.Names.ToList();

    // ------------------------------------------------------------------ the series
    /// <summary>
    /// The readings of <paramref name="valueCol"/> in the file's time order. Without a timestamp column the
    /// built DateTime column is used. start / end (inclusive) limit the period; filters keep one site /
    /// sensor category, or "__all__" analyses every site on its own.
    /// </summary>
    public static ExtractedSeries ExtractSeries(Frame df, string? timestampCol, string valueCol, string? start = null,
                                                string? end = null, IReadOnlyDictionary<string, string?>? filters = null)
    {
        var vcol = df[valueCol] ?? throw new DataLoadException($"Value column '{valueCol}' not found.");
        var values = vcol.ToNumbers();
        if (values.All(double.IsNaN)) throw new DataLoadException($"Column '{valueCol}' has no numeric data.");

        var timestamps = ResolveTimestamps(df, timestampCol);
        var idx = Enumerable.Range(0, df.RowCount).Where(i => !double.IsNaN(values[i])).ToList();
        var mask = FilterMask(df, filters);
        if (mask is not null)
        {
            idx = idx.Where(i => mask[i]).ToList();
            if (idx.Count == 0) throw new DataLoadException($"No readings in '{valueCol}' for {FilterLabel(filters)}.");
        }
        var allCols = AllColumns(df, filters);

        var startTs = ParseBound(start, "From");
        var endTs = ParseBound(end, "To");
        if (startTs is not null || endTs is not null)
        {
            if (startTs is not null && endTs is not null && startTs > endTs)
                throw new DataLoadException("The 'From' time is after the 'To' time.");
            var dts = timestamps.Times ?? (timestamps.Labels is not null
                ? timestamps.Labels.Select(l => DateParser.ToDateTime(l)).ToArray() : null);
            if (dts is null || idx.All(i => dts[i] is null))
                throw new DataLoadException("The time period filter needs a date/time column. " +
                                            "Choose DateTime (or another date column) as the timestamp column.");
            idx = idx.Where(i => dts[i] is { } t && (startTs is null || t >= startTs) && (endTs is null || t <= endTs)).ToList();
            if (idx.Count == 0) throw new DataLoadException("No readings fall inside the selected time period.");
        }

        List<string>? groups = null;
        var keyCols = KeyColumns(df, idx, allCols);
        if (keyCols.Count > 0)
        {
            var keys = idx.Select(i => string.Join(" - ", keyCols.Select(c => Py.Str(df[c]!.Values[i]).Trim()))).ToList();
            var order = new Dictionary<string, int>();
            foreach (var k in keys) order.TryAdd(k, order.Count);
            var pos = Enumerable.Range(0, idx.Count).OrderBy(p => order[keys[p]]).ToList();   // stable
            idx = pos.Select(p => idx[p]).ToList();
            groups = pos.Select(p => keys[p]).ToList();
        }

        var info = InfoColumns(df);
        var cats = CategoryColumns(df).Where(c => !info.Contains(c)).ToList();
        cats.AddRange(allCols.Where(c => PrimaryNames.Contains(Py.Norm(c))
                                         && df[c]!.NonBlankText().Distinct().Count() <= MaxCategoryValues));
        var extras = new Dictionary<string, List<object?>>();
        foreach (var c in info.Concat(cats))
            extras[c] = idx.Select(i => (object?)(Py.IsBlank(df[c]!.Values[i]) ? null : Py.Str(df[c]!.Values[i]).Trim())).ToList();
        var refCol = ReferenceColumn(df, valueCol);
        if (refCol is not null)
        {
            var rv = df[refCol]!.ToNumbers();
            extras[refCol] = idx.Select(i => double.IsNaN(rv[i]) ? null : (object?)Py.Round(rv[i], 4)).ToList();
        }

        return new ExtractedSeries
        {
            Timestamps = timestamps.Take(idx),
            Values = idx.Select(i => values[i]).ToArray(),
            Groups = groups,
            Extras = extras,
            Categories = cats,
            Meta = SeriesMetaFor(df, idx, valueCol),
        };
    }

    static object? Plain(object? v) => v switch
    {
        null => null,
        double d when double.IsNaN(d) => null,
        DateTime or TimeOnly => Py.Str(v),
        long or double or string or bool => v,
        _ => Py.Str(v),
    };

    static SeriesMeta SeriesMetaFor(Frame df, List<int> idx, string valueCol)
    {
        var meta = new SeriesMeta
        {
            SourceRows = df.SourceRows.Length == df.RowCount ? idx.Select(i => df.SourceRows[i]).ToList() : null,
        };
        string? epoch = df.EpochColumn;
        if (epoch is not null && df.Has(epoch))
        {
            var s = df[epoch]!.ToNumbers();
            var sel = idx.Select(i => s[i]).ToList();
            if (sel.All(v => !double.IsNaN(v)))
            {
                double scale = sel.Count(v => v > 1e11) / (double)Math.Max(sel.Count, 1) > 0.5 ? 1000.0 : 1.0;
                meta.UtcSeconds = sel.Select(v => v / scale).ToList();
            }
        }
        var measurement = df.Columns.Where(c => c.Name.EndsWith(']') && c.IsNumeric).Select(c => c.Name).ToHashSet();
        var skip = new HashSet<string?> { DateTimeCol, valueCol, df.DateColumn };
        foreach (var c in df.Columns)
        {
            if (skip.Contains(c.Name) || measurement.Contains(c.Name) || (c.IsNumeric && c.Name != epoch)) continue;
            meta.Context[c.Name] = idx.Select(i => Plain(c.Values[i])).ToList();
        }
        return meta;
    }

    /// <summary>(first, last, count) of the timestamp column; first/last null when it is not date/time.</summary>
    public static (DateTime? First, DateTime? Last, int Count) TimeRange(Frame df, string? timestampCol,
                                                                         IReadOnlyDictionary<string, string?>? filters = null)
    {
        var mask = FilterMask(df, filters);
        var rows = Enumerable.Range(0, df.RowCount).Where(i => mask is null || mask[i]).ToList();
        var ts = ResolveTimestamps(df, timestampCol);
        DateTime?[]? dts = ts.Times ?? (ts.Labels?.Select(l => DateParser.ToDateTime(l)).ToArray());
        if (dts is null) return (null, null, rows.Count);
        var valid = rows.Select(i => dts[i]).Where(t => t is not null).Select(t => t!.Value).ToList();
        if (valid.Count == 0) return (null, null, rows.Count);
        return (valid.Min(), valid.Max(), valid.Count);
    }

    static TimeAxis ResolveTimestamps(Frame df, string? timestampCol)
    {
        if (string.IsNullOrEmpty(timestampCol) && df.Has(DateTimeCol)) timestampCol = DateTimeCol;
        if (!string.IsNullOrEmpty(timestampCol) && df.Has(timestampCol)) return ToTimestamps(df, timestampCol!);
        return TimeAxis.RowNumbers(df.RowCount);
    }

    static TimeAxis ToTimestamps(Frame df, string col)
    {
        var c = df[col]!;
        if (col == df.EpochColumn || (c.IsNumeric && FractionBetween(c, 1e9, 1e13) > 0.95))
            return TimeAxis.FromTimes(EpochToLocal(c, SingleTimezone(df)));
        if (c.IsDateTime) return TimeAxis.FromTimes(c.Values.Select(v => v as DateTime?).ToArray());
        var parsed = c.Values.Select(DateParser.ToDateTime).ToArray();
        bool failed = c.Values.Where((v, i) => !Py.IsBlank(v) && parsed[i] is null).Any();
        if (!failed) return TimeAxis.FromTimes(parsed);
        return TimeAxis.FromLabels(c.Values.Select(v => Py.Str(v)).ToArray());     // raw values as labels
    }

    static double FractionBetween(Column c, double lo, double hi)
    {
        var v = c.ToNumbers().Where(x => !double.IsNaN(x)).ToList();
        return v.Count == 0 ? 0 : v.Count(x => x >= lo && x <= hi) / (double)v.Count;
    }

    static DateTime? ParseBound(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!DateParser.TryParse(value, out var t))
            throw new DataLoadException($"Could not read the '{label}' time: {value}");
        return t;
    }

    // ------------------------------------------------------------------ layout normalisation
    public static Frame NormalizeLayout(Frame input)
    {
        var df = input.Clone();
        foreach (var c in df.Columns) c.Name = c.Name.Trim();
        // drop empty rows, then empty columns
        var keepRows = Enumerable.Range(0, df.RowCount).Where(i => df.Columns.Any(c => !Py.IsBlank(c.Values[i]))).ToList();
        var srcRows = keepRows.Select(i => i + 2).ToList();          // line in the file (header = 1)
        df = df.TakeRows(keepRows);
        df.Columns.RemoveAll(c => c.Values.All(Py.IsBlank));
        if (df.RowCount == 0 || df.Columns.Count == 0) throw new DataLoadException("The sheet has no data rows.");
        RestoreReaderTypes(input, df);                                // pandas keeps the dtypes through dropna

        // 1. units row directly under the header
        var units = new Dictionary<string, string>();
        if (IsUnitsRow(df))
        {
            foreach (var c in df.Columns)
                if (c.Values[0] is string s) units[c.Name] = s.Trim();
            var rest = Enumerable.Range(1, df.RowCount - 1).ToList();
            var types = df.Columns.Select(c => c.Type).ToList();
            df = df.TakeRows(rest);
            for (int k = 0; k < df.Columns.Count; k++) df.Columns[k].Type = types[k];   // object stays object
            srcRows = srcRows.Skip(1).ToList();
        }

        // 2. text that is really numbers -> numbers
        foreach (var c in df.Columns)
        {
            if (c.Type != ColumnType.Object) continue;
            int nonNull = c.Values.Count(v => !Py.IsBlank(v));
            var conv = c.Values.Select(v => v is DateTime or TimeOnly ? double.NaN : Py.ToNumber(v)).ToArray();
            if (nonNull > 0 && conv.Count(x => !double.IsNaN(x)) / (double)nonNull >= 0.95)
            {
                bool ints = conv.All(x => !double.IsNaN(x) && x == Math.Floor(x) && Math.Abs(x) < 9e15);
                c.Values = conv.Select(x => double.IsNaN(x) ? null : ints ? (object?)(long)x : x).ToArray();
                c.Type = ints ? ColumnType.Int : ColumnType.Float;
            }
        }

        // 3. epoch (UTC seconds) column
        string? epochCol = FindEpochColumn(df, units);

        // 4. DateTime from Date + Time
        string? dateCol = FindNamed(df, DateNames), timeCol = FindNamed(df, TimeNames);
        bool built = false;
        if (dateCol is not null && timeCol is not null && !df.Has(DateTimeCol))
        {
            var combined = CombineDateTime(df[dateCol]!, df[timeCol]!);
            if (combined.Count(t => t is not null) / (double)combined.Length >= 0.9)
            {
                df.Columns.Insert(0, new Column(DateTimeCol, combined.Cast<object?>().ToArray(), ColumnType.DateTime));
                built = true;
            }
        }
        if (!built && epochCol is not null && !df.Has(DateTimeCol))
        {
            df.Columns.Insert(0, new Column(DateTimeCol, EpochToLocal(df[epochCol]!, SingleTimezone(df)).Cast<object?>().ToArray(),
                                            ColumnType.DateTime));
            built = true;
        }

        // 5. chronological order (UTC epoch is DST-safe; local time is not); missing values last
        List<int>? order = null;
        if (epochCol is not null)
        {
            var e = df[epochCol]!.ToNumbers();
            order = Enumerable.Range(0, df.RowCount).OrderBy(i => double.IsNaN(e[i]) ? 1 : 0).ThenBy(i => double.IsNaN(e[i]) ? 0 : e[i]).ToList();
        }
        else if (built)
        {
            var t = df[DateTimeCol]!.Values;
            order = Enumerable.Range(0, df.RowCount).OrderBy(i => t[i] is null ? 1 : 0).ThenBy(i => t[i] as DateTime? ?? default).ToList();
        }
        if (order is not null)
        {
            var types = df.Columns.Select(c => c.Type).ToList();
            df = df.TakeRows(order);
            for (int k = 0; k < df.Columns.Count; k++) df.Columns[k].Type = types[k];
            srcRows = order.Select(i => srcRows[i]).ToList();
        }

        // 6. units in the measurement column names
        var skip = new HashSet<string?> { DateTimeCol, dateCol, timeCol, epochCol };
        var measurement = df.Columns.Where(c => !skip.Contains(c.Name) && c.IsNumericNotBool).ToList();
        foreach (var c in measurement)
            if (units.TryGetValue(c.Name, out var u) && u.Length > 0) c.Name = $"{c.Name} [{u}]";

        // 7. column order: DateTime, measurements, everything else
        if (built)
        {
            var dtc = df[DateTimeCol]!;
            var rest = df.Columns.Where(c => c != dtc && !measurement.Contains(c)).ToList();
            df.Columns.Clear();
            df.Columns.Add(dtc);
            df.Columns.AddRange(measurement);
            df.Columns.AddRange(rest);
        }
        df.SourceRows = srcRows.ToArray();
        df.Units = units;
        df.EpochColumn = epochCol;
        df.DateColumn = dateCol;
        return df;
    }

    /// <summary>Columns keep the type the reader gave them (a text CSV column stays text after dropna).</summary>
    static void RestoreReaderTypes(Frame input, Frame df)
    {
        foreach (var c in df.Columns)
        {
            var orig = input.Columns.FirstOrDefault(o => o.Name.Trim() == c.Name);
            if (orig is not null) c.Type = orig.Type;
        }
    }

    /// <summary>Anything that is data rather than a unit label.</summary>
    public static bool LooksLikeValue(object? v)
    {
        if (Py.IsBlank(v)) return false;
        if (v is not string s) return true;
        s = s.Trim();
        if (Py.TryParseFloat(s, out _)) return true;
        return DateParser.TryParse(s, out _);
    }

    static bool IsUnitsRow(Frame df)
    {
        if (df.RowCount < 3) return false;
        int checkedCols = 0;
        int below = Math.Min(df.RowCount, 51);
        foreach (var c in df.Columns)
        {
            var v = c.Values[0];
            if (Py.IsBlank(v)) continue;
            checkedCols++;
            if (v is not string || LooksLikeValue(v)) return false;
            var colBelow = Enumerable.Range(1, below - 1).Select(i => c.Values[i]).Where(x => !Py.IsBlank(x)).ToList();
            if (colBelow.Count == 0) return false;
            if (colBelow.Count(LooksLikeValue) / (double)colBelow.Count < 0.9) return false;
        }
        return checkedCols > 0;
    }

    static string? FindNamed(Frame df, HashSet<string> names) =>
        df.Columns.FirstOrDefault(c => names.Contains(c.Name.Trim().ToLowerInvariant()))?.Name;

    static string? FindEpochColumn(Frame df, Dictionary<string, string> units)
    {
        foreach (var c in df.Columns)
        {
            if (!c.IsNumeric) continue;
            bool named = EpochHints.Any(h => c.Name.ToLowerInvariant().Contains(h));
            bool unitOk = EpochUnits.Contains(units.GetValueOrDefault(c.Name, "").Trim().ToLowerInvariant());
            if (!(named || unitOk)) continue;
            var s = c.ToNumbers().Where(x => !double.IsNaN(x)).ToList();
            if (s.Count == 0) continue;
            double a = s.Count(x => x >= 1e9 && x <= 1e10) / (double)s.Count;
            double b = s.Count(x => x >= 1e12 && x <= 1e13) / (double)s.Count;
            if (a > 0.95 || b > 0.95) return c.Name;
        }
        return null;
    }

    static string? SingleTimezone(Frame df)
    {
        var tz = FindNamed(df, ["timezone", "time zone", "tz"]);
        if (tz is null) return null;
        var zones = df[tz]!.NonBlankText().Distinct().ToList();
        return zones.Count == 1 ? zones[0] : null;
    }

    /// <summary>UTC epoch seconds (or ms) to local wall time in the file's time zone.</summary>
    public static DateTime?[] EpochToLocal(Column c, string? tz)
    {
        var s = c.ToNumbers();
        var nn = s.Where(x => !double.IsNaN(x)).ToList();
        bool ms = nn.Count > 0 && nn.Count(x => x > 1e11) / (double)nn.Count > 0.5;
        TimeZoneInfo? zone = null;
        if (!string.IsNullOrEmpty(tz))
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(tz); } catch (Exception) { zone = null; }
        return s.Select(x =>
        {
            if (double.IsNaN(x)) return (DateTime?)null;
            var utc = DateTime.SpecifyKind(DateTime.UnixEpoch.AddTicks((long)Math.Round(ms ? x * 1e4 : x * 1e7)), DateTimeKind.Utc);
            var local = zone is null ? utc : TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            return DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        }).ToArray();
    }

    static bool ExcelSerial(object? v) => v is double or long && Py.ToNumber(v) is >= 20000 and <= 80000;

    static TimeSpan? TimeToTimedelta(object? v)
    {
        if (Py.IsBlank(v)) return null;
        if (v is DateTime dt) return dt.TimeOfDay;
        if (v is TimeOnly t) return t.ToTimeSpan();
        if (v is double or long)
        {
            double d = Py.ToNumber(v);
            // a fraction of a day; Excel keeps times to the millisecond
            return d >= 0 && d < 1 ? TimeSpan.FromMilliseconds(Math.Round(d * 86400000.0)) : null;
        }
        string s = Py.Str(v).Trim();
        if (DateParser.ParseTimedelta(s) is { } ts) return ts;
        return DateParser.TryParse(s, out var p) ? new TimeSpan(p.Hour, p.Minute, p.Second) : null;
    }

    static DateTime?[] CombineDateTime(Column dates, Column times)
    {
        int n = dates.Length;
        var d = new DateTime?[n];
        bool serialCheck = dates.Type is ColumnType.Object or ColumnType.Float or ColumnType.Int;
        var serial = serialCheck ? dates.Values.Select(ExcelSerial).ToArray() : new bool[n];
        for (int i = 0; i < n; i++)
            d[i] = serial[i] ? new DateTime(1899, 12, 30).AddDays(Py.ToNumber(dates.Values[i])) : DateParser.ToDateTime(dates.Values[i]);
        if (d.Count(x => x is null) / (double)n > 0.5)    // text dates like 08/01/2025
            for (int i = 0; i < n; i++)
                d[i] = DateTime.TryParseExact(Py.Str(dates.Values[i]), "MM/dd/yyyy", CultureInfo.InvariantCulture,
                                              DateTimeStyles.None, out var x) ? x : null;
        var result = new DateTime?[n];
        for (int i = 0; i < n; i++)
        {
            var t = TimeToTimedelta(times.Values[i]);
            result[i] = d[i] is { } day && t is { } tod ? day.Date + tod : null;
        }
        return result;
    }
}
