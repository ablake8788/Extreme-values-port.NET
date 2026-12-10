using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Data;

/// <summary>pandas dtype of a column, as far as the app cares.</summary>
public enum ColumnType { Float, Int, Bool, DateTime, Object }

/// <summary>
/// One column of a table read from a file. Cell values are null (missing), double, long, bool,
/// string, DateTime or TimeOnly - the same kinds pandas holds after read_csv / read_excel.
/// </summary>
public sealed class Column
{
    public string Name { get; set; }
    public object?[] Values { get; set; }
    public ColumnType Type { get; set; }

    public Column(string name, object?[] values, ColumnType? type = null)
    {
        Name = name;
        Values = values;
        Type = type ?? Infer(values);
    }

    public bool IsNumeric => Type is ColumnType.Float or ColumnType.Int or ColumnType.Bool;   // pandas is_numeric_dtype
    public bool IsNumericNotBool => Type is ColumnType.Float or ColumnType.Int;
    public bool IsDateTime => Type == ColumnType.DateTime;
    public int Length => Values.Length;

    /// <summary>The dtype pandas would give an array of these values.</summary>
    public static ColumnType Infer(object?[] values)
    {
        bool any = false, allNum = true, allInt = true, allBool = true, allDate = true, hasNull = false;
        foreach (var v in values)
        {
            if (Py.IsBlank(v)) { hasNull = true; continue; }
            any = true;
            switch (v)
            {
                case long or int: allBool = false; allDate = false; break;
                case double: allInt = false; allBool = false; allDate = false; break;
                case bool: allNum = false; allInt = false; allDate = false; break;
                case DateTime: allNum = false; allInt = false; allBool = false; break;
                default: allNum = allInt = allBool = allDate = false; break;
            }
        }
        if (!any) return ColumnType.Float;
        if (allBool) return hasNull ? ColumnType.Object : ColumnType.Bool;
        if (allNum) return allInt && !hasNull ? ColumnType.Int : ColumnType.Float;
        if (allDate) return ColumnType.DateTime;
        return ColumnType.Object;
    }

    /// <summary>Numbers of the column (pd.to_numeric errors="coerce").</summary>
    public double[] ToNumbers() => Values.Select(Py.ToNumber).ToArray();

    /// <summary>df[c].dropna().astype(str).str.strip()</summary>
    public IEnumerable<string> NonBlankText() => Values.Where(v => !Py.IsBlank(v)).Select(v => Py.Str(v).Trim());

    public Column Take(IReadOnlyList<int> rows) => new(Name, rows.Select(i => Values[i]).ToArray(), Type);
}

/// <summary>A table read from an uploaded file (Python: the pandas DataFrame plus df.attrs).</summary>
public sealed class Frame
{
    public List<Column> Columns { get; } = [];
    public int RowCount => Columns.Count == 0 ? 0 : Columns[0].Length;

    /// <summary>Line of each data row in the file (header = line 1).</summary>
    public int[] SourceRows { get; set; } = [];
    public Dictionary<string, string> Units { get; set; } = [];
    public string? EpochColumn { get; set; }
    public string? DateColumn { get; set; }

    public Column? this[string name] => Columns.FirstOrDefault(c => c.Name == name);
    public bool Has(string? name) => name is not null && Columns.Any(c => c.Name == name);
    public IEnumerable<string> Names => Columns.Select(c => c.Name);

    public Frame Clone()
    {
        var f = new Frame { SourceRows = (int[])SourceRows.Clone(), Units = new(Units), EpochColumn = EpochColumn, DateColumn = DateColumn };
        foreach (var c in Columns) f.Columns.Add(new Column(c.Name, (object?[])c.Values.Clone(), c.Type));
        return f;
    }

    public Frame TakeRows(IReadOnlyList<int> rows)
    {
        var f = new Frame
        {
            SourceRows = SourceRows.Length == RowCount ? rows.Select(i => SourceRows[i]).ToArray() : [],
            Units = new(Units), EpochColumn = EpochColumn, DateColumn = DateColumn,
        };
        foreach (var c in Columns) f.Columns.Add(c.Take(rows));
        return f;
    }
}
