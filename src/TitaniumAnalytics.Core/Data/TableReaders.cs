using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Data;

/// <summary>Raw table as read from a file, before the layout is normalised.</summary>
public static class TableReaders
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // pandas read_csv default missing-value markers
    static readonly HashSet<string> NaValues =
    [
        "", "#N/A", "#N/A N/A", "#NA", "-1.#IND", "-1.#QNAN", "-NaN", "-nan", "1.#IND", "1.#QNAN",
        "<NA>", "N/A", "NA", "NULL", "NaN", "None", "n/a", "nan", "null",
    ];

    /// <summary>Unique column names the way pandas makes them ("Unnamed: 3", "Value.1").</summary>
    static List<string> HeaderNames(IReadOnlyList<string?> raw)
    {
        var names = new List<string>();
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < raw.Count; i++)
        {
            string name = string.IsNullOrEmpty(raw[i]) ? $"Unnamed: {i}" : raw[i]!;
            if (seen.TryGetValue(name, out int k))
            {
                string candidate;
                do { k++; candidate = $"{name}.{k}"; } while (seen.ContainsKey(candidate));
                seen[name] = k;
                seen[candidate] = 0;
                name = candidate;
            }
            else seen[name] = 0;
            names.Add(name);
        }
        return names;
    }

    // ------------------------------------------------------------------ CSV
    public static Frame ReadCsv(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var rows = ParseCsv(reader).ToList();
        if (rows.Count == 0) throw new DataLoadException("No columns to parse from file");
        var header = HeaderNames(rows[0]);
        int width = Math.Max(header.Count, rows.Skip(1).Select(r => r.Count).DefaultIfEmpty(0).Max());
        while (header.Count < width) header.Add($"Unnamed: {header.Count}");
        var frame = new Frame();
        int n = rows.Count - 1;
        for (int c = 0; c < width; c++)
        {
            var text = new string?[n];
            for (int r = 0; r < n; r++)
            {
                var row = rows[r + 1];
                string? cell = c < row.Count ? row[c] : null;
                text[r] = cell is null || NaValues.Contains(cell) ? null : cell;
            }
            frame.Columns.Add(CsvColumn(header[c], text));
        }
        return frame;
    }

    /// <summary>pandas read_csv type inference for one column: int, float, bool or text.</summary>
    static Column CsvColumn(string name, string?[] text)
    {
        bool allInt = true, allNum = true, allBool = true, any = false;
        foreach (var s in text)
        {
            if (s is null) continue;
            any = true;
            string t = s.Trim();
            if (!long.TryParse(t, NumberStyles.AllowLeadingSign, Inv, out _)) allInt = false;
            if (!Py.TryParseFloat(t, out _)) allNum = false;
            if (!(t is "True" or "False" or "TRUE" or "FALSE" or "true" or "false")) allBool = false;
            if (!allInt && !allNum && !allBool) break;
        }
        bool hasNull = text.Any(s => s is null);
        if (!any) return new Column(name, new object?[text.Length], ColumnType.Float);
        if (allInt && !hasNull)
            return new Column(name, text.Select(s => (object?)long.Parse(s!.Trim(), Inv)).ToArray(), ColumnType.Int);
        if (allNum)
            return new Column(name, text.Select(s => s is null ? null : (object?)(Py.TryParseFloat(s, out var d) ? d : double.NaN)).ToArray(), ColumnType.Float);
        if (allBool && !hasNull)
            return new Column(name, text.Select(s => (object?)(s!.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))).ToArray(), ColumnType.Bool);
        return new Column(name, text.Select(s => (object?)s).ToArray(), ColumnType.Object);
    }

    static IEnumerable<List<string?>> ParseCsv(TextReader reader)
    {
        var row = new List<string?>();
        var field = new StringBuilder();
        bool inQuotes = false, fieldStarted = false, any = false;
        int ch;
        while ((ch = reader.Read()) != -1)
        {
            char c = (char)ch;
            any = true;
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { field.Append('"'); reader.Read(); }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"' when !fieldStarted || field.Length == 0:
                    inQuotes = true; fieldStarted = true; break;
                case ',':
                    row.Add(field.ToString()); field.Clear(); fieldStarted = false; break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString()); field.Clear(); fieldStarted = false;
                    if (!(row.Count == 1 && row[0]!.Length == 0)) yield return row;   // blank lines are skipped
                    row = [];
                    break;
                default:
                    field.Append(c); fieldStarted = true; break;
            }
        }
        if (any && (field.Length > 0 || row.Count > 0))
        {
            row.Add(field.ToString());
            if (!(row.Count == 1 && row[0]!.Length == 0)) yield return row;
        }
    }

    // ------------------------------------------------------------------ XLSX
    /// <summary>Sheet names from xl/workbook.xml (in workbook order).</summary>
    public static List<string> ListSheets(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return WorkbookSheets(zip).Select(s => s.Name).ToList();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException)
        {
            throw new DataLoadException($"Could not open workbook: {ex.Message}");
        }
    }

    static List<(string Name, string Target)> WorkbookSheets(ZipArchive zip)
    {
        var rels = new Dictionary<string, string>();
        var relEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (relEntry is not null)
        {
            using var rs = relEntry.Open();
            var doc = new XmlDocument();
            doc.Load(rs);
            foreach (XmlElement r in doc.GetElementsByTagName("Relationship"))
            {
                string target = r.GetAttribute("Target");
                target = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
                rels[r.GetAttribute("Id")] = target;
            }
        }
        var wb = zip.GetEntry("xl/workbook.xml") ?? throw new DataLoadException("Could not open workbook: no xl/workbook.xml");
        using var ws = wb.Open();
        var wdoc = new XmlDocument();
        wdoc.Load(ws);
        var list = new List<(string, string)>();
        int k = 0;
        foreach (XmlElement s in wdoc.GetElementsByTagName("sheet"))
        {
            k++;
            string rid = s.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
            string target = rels.TryGetValue(rid, out var t) ? t : $"xl/worksheets/sheet{k}.xml";
            list.Add((s.GetAttribute("name"), target));
        }
        return list;
    }

    /// <summary>pd.read_excel(path, sheet_name) with the header in the first row.</summary>
    public static Frame ReadXlsx(string path, string? sheetName = null)
    {
        using var zip = ZipFile.OpenRead(path);
        var sheets = WorkbookSheets(zip);
        if (sheets.Count == 0) throw new DataLoadException("The workbook has no sheets.");
        var sheet = sheetName is null ? sheets[0] : sheets.FirstOrDefault(s => s.Name == sheetName);
        if (sheet.Name is null) throw new DataLoadException($"Worksheet named '{sheetName}' not found");
        var shared = ReadSharedStrings(zip);
        var (dateStyles, timeOnlyStyles) = ReadStyles(zip);
        bool date1904 = Is1904(zip);
        var entry = zip.GetEntry(sheet.Target) ?? throw new DataLoadException($"Sheet '{sheet.Name}' has no data.");

        var cells = new SortedDictionary<int, Dictionary<int, object?>>();
        int maxCol = -1;
        using (var s = entry.Open())
        using (var xr = XmlReader.Create(s, new XmlReaderSettings { IgnoreWhitespace = false }))
        {
            // one pass over the XML events: <row r> <c r t s> <v>..</v> | <is><t>..</t></is> </c>
            int rowIdx = -1, col = -1, lastCol = -1;
            string? type = null, style = null;
            var v = new StringBuilder(); var inline = new StringBuilder();
            bool inV = false, inIs = false, inT = false, inCell = false, hasV = false, hasIs = false;
            while (xr.Read())
            {
                switch (xr.NodeType)
                {
                    case XmlNodeType.Element:
                        switch (xr.LocalName)
                        {
                            case "row":
                                string? r = xr.GetAttribute("r");
                                rowIdx = r is not null ? int.Parse(r, Inv) - 1 : rowIdx + 1;
                                lastCol = -1;
                                break;
                            case "c":
                                string? reference = xr.GetAttribute("r");
                                col = reference is not null ? ColumnIndex(reference) : lastCol + 1;
                                lastCol = col;
                                type = xr.GetAttribute("t"); style = xr.GetAttribute("s");
                                v.Clear(); inline.Clear(); hasV = hasIs = false;
                                inCell = !xr.IsEmptyElement;
                                break;
                            case "v" when inCell: inV = !xr.IsEmptyElement; hasV = true; break;
                            case "is" when inCell: inIs = !xr.IsEmptyElement; hasIs = true; break;
                            case "t" when inIs: inT = !xr.IsEmptyElement; break;
                            case "rPh" when inIs: xr.Skip(); break;
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.SignificantWhitespace:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.CDATA:
                        if (inV) v.Append(xr.Value);
                        else if (inT) inline.Append(xr.Value);
                        break;
                    case XmlNodeType.EndElement:
                        switch (xr.LocalName)
                        {
                            case "v": inV = false; break;
                            case "t": inT = false; break;
                            case "is": inIs = false; break;
                            case "c" when inCell:
                                inCell = false;
                                object? value = CellValue(type, hasV ? v.ToString() : null, hasIs ? inline.ToString() : null,
                                                          style, shared, dateStyles, timeOnlyStyles, date1904);
                                if (value is null) break;
                                if (!cells.TryGetValue(rowIdx, out var row)) cells[rowIdx] = row = [];
                                row[col] = value;
                                maxCol = Math.Max(maxCol, col);
                                break;
                        }
                        break;
                }
            }
        }
        if (cells.Count == 0) throw new DataLoadException("The sheet has no data rows.");
        int first = cells.Keys.First();
        int last = cells.Keys.Last();
        var headerRow = cells[first];
        var header = HeaderNames(Enumerable.Range(0, maxCol + 1)
            .Select(c => headerRow.TryGetValue(c, out var h) && h is not null ? Py.Str(h) : null).ToList());
        int n = last - first;
        var frame = new Frame();
        for (int c = 0; c <= maxCol; c++)
        {
            var vals = new object?[n];
            for (int r = 0; r < n; r++)
                if (cells.TryGetValue(first + 1 + r, out var row) && row.TryGetValue(c, out var val)) vals[r] = val;
            frame.Columns.Add(new Column(header[c], vals));
        }
        return frame;
    }

    static object? CellValue(string? type, string? v, string? inline, string? style, List<string> shared,
                             HashSet<int> dateStyles, HashSet<int> timeOnlyStyles, bool date1904)
    {
        switch (type)
        {
            case "s": return v is null ? null : shared[int.Parse(v, Inv)];
            case "inlineStr": return inline;
            case "str": return v;
            case "b": return v == "1";
            case "e": return null;
            case "d": return v is not null && DateTime.TryParse(v, Inv, DateTimeStyles.RoundtripKind, out var dd) ? dd : null;
        }
        if (v is null || !double.TryParse(v, NumberStyles.Float, Inv, out double num)) return null;
        int s = style is null ? 0 : int.Parse(style, Inv);
        if (dateStyles.Contains(s))
        {
            if (timeOnlyStyles.Contains(s) || (num < 1 && num >= 0))
            {
                long ticks = (long)Math.Round((num - Math.Floor(num)) * TimeSpan.TicksPerDay / TimeSpan.TicksPerMillisecond) * TimeSpan.TicksPerMillisecond;
                if (ticks >= TimeSpan.TicksPerDay) ticks = TimeSpan.TicksPerDay - 1;
                if (num < 1) return new TimeOnly(ticks);
            }
            var origin = date1904 ? new DateTime(1904, 1, 1) : new DateTime(1899, 12, 30);
            long ms = (long)Math.Round(num * 86400000.0);
            return origin.AddMilliseconds(ms);
        }
        // pandas' Excel reader gives whole numbers as int
        if (num == Math.Floor(num) && Math.Abs(num) < 9e15) return (long)num;
        return num;
    }

    static int ColumnIndex(string reference)
    {
        int col = 0;
        foreach (char ch in reference)
        {
            if (ch is >= 'A' and <= 'Z') col = col * 26 + (ch - 'A' + 1);
            else break;
        }
        return col - 1;
    }

    static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var e = zip.GetEntry("xl/sharedStrings.xml");
        if (e is null) return list;
        using var s = e.Open();
        using var xr = XmlReader.Create(s);
        var sb = new StringBuilder();
        bool inSi = false, inT = false;
        while (xr.Read())
        {
            switch (xr.NodeType)
            {
                case XmlNodeType.Element:
                    if (xr.LocalName == "si") { sb.Clear(); if (xr.IsEmptyElement) list.Add(""); else inSi = true; }
                    else if (xr.LocalName == "rPh" && inSi) xr.Skip();
                    else if (xr.LocalName == "t" && inSi) inT = !xr.IsEmptyElement;
                    break;
                case XmlNodeType.Text: case XmlNodeType.Whitespace: case XmlNodeType.SignificantWhitespace: case XmlNodeType.CDATA:
                    if (inT) sb.Append(xr.Value);
                    break;
                case XmlNodeType.EndElement:
                    if (xr.LocalName == "t") inT = false;
                    else if (xr.LocalName == "si") { list.Add(sb.ToString()); inSi = false; }
                    break;
            }
        }
        return list;
    }

    static bool Is1904(ZipArchive zip)
    {
        var e = zip.GetEntry("xl/workbook.xml");
        if (e is null) return false;
        using var s = e.Open();
        var doc = new XmlDocument();
        doc.Load(s);
        var pr = doc.GetElementsByTagName("workbookPr").OfType<XmlElement>().FirstOrDefault();
        var v = pr?.GetAttribute("date1904");
        return v is "1" or "true";
    }

    /// <summary>Indexes of the cell styles that show dates / times, and of those that show only a time.</summary>
    static (HashSet<int> Dates, HashSet<int> TimeOnly) ReadStyles(ZipArchive zip)
    {
        var dates = new HashSet<int>(); var times = new HashSet<int>();
        var e = zip.GetEntry("xl/styles.xml");
        if (e is null) return (dates, times);
        using var s = e.Open();
        var doc = new XmlDocument();
        doc.Load(s);
        var custom = new Dictionary<int, string>();
        foreach (XmlElement nf in doc.GetElementsByTagName("numFmt"))
            custom[int.Parse(nf.GetAttribute("numFmtId"), Inv)] = nf.GetAttribute("formatCode");
        var cellXfs = doc.GetElementsByTagName("cellXfs").OfType<XmlElement>().FirstOrDefault();
        if (cellXfs is null) return (dates, times);
        int i = 0;
        foreach (XmlElement xf in cellXfs.GetElementsByTagName("xf"))
        {
            int id = int.TryParse(xf.GetAttribute("numFmtId"), out var x) ? x : 0;
            var (isDate, isTime) = custom.TryGetValue(id, out var code) ? Classify(code) : Builtin(id);
            if (isDate || isTime) dates.Add(i);
            if (isTime && !isDate) times.Add(i);
            i++;
        }
        return (dates, times);

        static (bool, bool) Builtin(int id) => id switch
        {
            14 or 15 or 16 or 17 or 22 or 27 or 30 or 36 or 50 or 57 => (true, id == 22),
            18 or 19 or 20 or 21 or 45 or 46 or 47 => (false, true),
            _ => (false, false),
        };

        static (bool Date, bool Time) Classify(string code)
        {
            var sb = new StringBuilder();
            bool quoted = false, bracket = false;
            foreach (char ch in code)
            {
                if (ch == '"') { quoted = !quoted; continue; }
                if (quoted) continue;
                if (ch == '[') { bracket = true; continue; }
                if (ch == ']') { bracket = false; continue; }
                if (bracket) continue;
                sb.Append(char.ToLowerInvariant(ch));
            }
            string c = sb.ToString().Split(';')[0];
            bool date = c.Contains('y') || c.Contains('d');
            bool time = c.Contains('h') || c.Contains('s');
            if (!date && !time && c.Contains('m') && !c.Contains('0') && !c.Contains('#')) date = true;   // "mmm"
            return (date, time);
        }
    }
}

public sealed class DataLoadException(string message) : Exception(message);
