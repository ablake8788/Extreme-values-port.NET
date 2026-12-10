using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace TitaniumAnalytics.Reports.Ooxml;

/// <summary>Cell look: font, fill, alignment, border and number format (what the Python reports set with openpyxl).</summary>
public sealed record XStyle
{
    public string Font { get; init; } = "Calibri";
    public double Size { get; init; } = 11;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public string Color { get; init; } = "000000";
    public string? Fill { get; init; }
    public bool Wrap { get; init; }
    /// <summary>top | center | bottom (null = Excel's default, bottom).</summary>
    public string? Vertical { get; init; }
    /// <summary>left | center | right (null = general).</summary>
    public string? Horizontal { get; init; }
    /// <summary>Box border colour (thin, all four sides).</summary>
    public string? Box { get; init; }
    /// <summary>Bottom border colour only (thin).</summary>
    public string? Bottom { get; init; }
    public string? NumberFormat { get; init; }

    public static readonly XStyle Default = new();
}

/// <summary>One worksheet. Rows and columns count from 1, as in Excel.</summary>
public sealed class XSheet
{
    internal sealed record Cell(object? Value, XStyle? Style);
    internal readonly SortedDictionary<int, SortedDictionary<int, Cell>> Cells = [];
    internal readonly Dictionary<int, double> Widths = [];
    internal readonly Dictionary<int, double> Heights = [];
    internal readonly List<string> Merges = [];
    internal readonly List<(string Ref, string Location)> Links = [];
    internal readonly List<(string Range, string Color, double? Min, double? Max)> DataBars = [];
    internal readonly List<(ChartSpec Chart, int Row, int Col, int WidthPx, int HeightPx)> Charts = [];
    internal (int StartRow, IReadOnlyList<object?[]> Rows, XStyle?[] Styles)? Block;

    public string Name { get; }
    public bool ShowGridLines { get; set; } = true;
    public bool Hidden { get; set; }
    public string? TabColor { get; set; }
    public (int Row, int Col)? Freeze { get; set; }
    public string? AutoFilter { get; set; }

    internal XSheet(string name) => Name = name;

    public static string Ref(int row, int col) => ChartSpec.Letters(col - 1) + row.ToString(CultureInfo.InvariantCulture);

    public static (int Row, int Col) Parse(string a1)
    {
        int i = 0, col = 0;
        while (i < a1.Length && char.IsLetter(a1[i])) col = col * 26 + (char.ToUpperInvariant(a1[i++]) - 'A' + 1);
        return (int.Parse(a1[i..], CultureInfo.InvariantCulture), col);
    }

    public void Set(int row, int col, object? value, XStyle? style = null)
    {
        if (!Cells.TryGetValue(row, out var r)) Cells[row] = r = [];
        r[col] = new Cell(value, style);
    }

    public void Set(string a1, object? value, XStyle? style = null)
    {
        var (r, c) = Parse(a1);
        Set(r, c, value, style);
    }

    /// <summary>Gives cells a style, keeping their values (openpyxl: setting .fill on an empty cell).</summary>
    public void StyleRange(int row, int c1, int c2, XStyle style)
    {
        for (int c = c1; c <= c2; c++)
        {
            object? v = Cells.TryGetValue(row, out var r) && r.TryGetValue(c, out var cell) ? cell.Value : null;
            Set(row, c, v, style);
        }
    }

    public XStyle? GetStyle(int row, int col) => Cells.TryGetValue(row, out var r) && r.TryGetValue(col, out var c) ? c.Style : null;

    public object? Get(int row, int col) => Cells.TryGetValue(row, out var r) && r.TryGetValue(col, out var c) ? c.Value : null;

    public void Width(int col, double chars) => Widths[col] = chars;
    public void Width(string letters, double chars) => Widths[Parse(letters + "1").Col] = chars;
    public void Height(int row, double points) => Heights[row] = points;
    public void Merge(int r1, int c1, int r2, int c2) => Merges.Add($"{Ref(r1, c1)}:{Ref(r2, c2)}");
    public void Merge(string range) => Merges.Add(range);
    /// <summary>A link to a place in the workbook, e.g. "'Summary'!A1".</summary>
    public void Link(int row, int col, string location) => Links.Add((Ref(row, col), location));
    public void Link(string a1, string location) => Links.Add((a1, location));
    /// <summary>A data bar; min / max null = the lowest / highest value of the range.</summary>
    public void DataBar(string range, string color, double? min = null, double? max = null) => DataBars.Add((range, color, min, max));
    /// <summary>A native Excel chart with its top-left corner at the cell; its data goes on a hidden sheet.</summary>
    public void Chart(ChartSpec chart, int row, int col, int widthPx, int heightPx) => Charts.Add((chart, row, col, widthPx, heightPx));

    /// <summary>Many rows written straight to the file (the Data tab): rows[i] goes to StartRow + i, styles per column.</summary>
    public void Rows(int startRow, IReadOnlyList<object?[]> rows, XStyle?[] columnStyles) => Block = (startRow, rows, columnStyles);
}

/// <summary>
/// Excel (.xlsx) writer - SpreadsheetML written directly (no NuGet). Values are written as values (no formulas),
/// as in the Python reports. Charts are native Excel charts.
/// </summary>
public sealed class XlsxBuilder
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string X(string? s) => SecurityElement.Escape(StripInvalid(s ?? "")) ?? "";

    /// <summary>XML 1.0 cannot carry most control characters.</summary>
    static string StripInvalid(string s)
    {
        if (!s.Any(ch => ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r')) return s;
        return new string(s.Where(ch => ch >= 0x20 || ch == '\t' || ch == '\n' || ch == '\r').ToArray());
    }

    readonly List<XSheet> _sheets = [];
    public XSheet AddSheet(string name)
    {
        var s = new XSheet(SafeName(name, _sheets.Select(x => x.Name)));
        _sheets.Add(s);
        return s;
    }

    public IReadOnlyList<XSheet> Sheets => _sheets;

    /// <summary>Excel sheet names: at most 31 characters, none of []:*?/\ and unique.</summary>
    public static string SafeName(string name, IEnumerable<string> taken)
    {
        var n = new string(name.Select(ch => "[]:*?/\\".Contains(ch) ? '_' : ch).ToArray()).Trim('\'');
        if (n.Length == 0) n = "Sheet";
        if (n.Length > 31) n = n[..31];
        var set = taken.Select(t => t.ToLowerInvariant()).ToHashSet();
        string b = n;
        for (int k = 2; set.Contains(n.ToLowerInvariant()); k++) n = (b.Length > 27 ? b[..27] : b) + $" ({k})";
        return n;
    }

    // ------------------------------------------------------------------ styles
    readonly List<string> _fonts = [];
    readonly List<string> _fills = [];
    readonly List<string> _borders = [];
    readonly List<(int Id, string Code)> _numFmts = [];
    readonly List<string> _xfs = [];
    readonly Dictionary<XStyle, int> _styleIds = [];

    int Index(List<string> list, string xml)
    {
        int i = list.IndexOf(xml);
        if (i >= 0) return i;
        list.Add(xml);
        return list.Count - 1;
    }

    static readonly Dictionary<string, int> BuiltInFormats = new()
    {
        ["General"] = 0, ["0"] = 1, ["0.00"] = 2, ["#,##0"] = 3, ["#,##0.00"] = 4, ["0%"] = 9, ["0.00%"] = 10,
        ["mm-dd-yy"] = 14, ["h:mm"] = 20, ["@"] = 49,
    };

    int StyleId(XStyle? st)
    {
        st ??= XStyle.Default;
        if (_styleIds.TryGetValue(st, out var id)) return id;
        if (_fonts.Count == 0)
        {
            Index(_fonts, FontXml(XStyle.Default));
            _fills.Add("<fill><patternFill patternType=\"none\"/></fill>");
            _fills.Add("<fill><patternFill patternType=\"gray125\"/></fill>");
            _borders.Add("<border><left/><right/><top/><bottom/><diagonal/></border>");
            _xfs.Add("<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>");
            _styleIds[XStyle.Default] = 0;
            if (st == XStyle.Default) return 0;
        }
        int font = Index(_fonts, FontXml(st));
        int fill = st.Fill is { } f ? Index(_fills, $"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF{f}\"/><bgColor indexed=\"64\"/></patternFill></fill>") : 0;
        int border = 0;
        if (st.Box is { } b)
            border = Index(_borders, $"<border><left style=\"thin\"><color rgb=\"FF{b}\"/></left><right style=\"thin\"><color rgb=\"FF{b}\"/></right><top style=\"thin\"><color rgb=\"FF{b}\"/></top><bottom style=\"thin\"><color rgb=\"FF{b}\"/></bottom><diagonal/></border>");
        else if (st.Bottom is { } bb)
            border = Index(_borders, $"<border><left/><right/><top/><bottom style=\"thin\"><color rgb=\"FF{bb}\"/></bottom><diagonal/></border>");
        int fmt = 0;
        if (st.NumberFormat is { } nf && !BuiltInFormats.TryGetValue(nf, out fmt))
        {
            var known = _numFmts.FirstOrDefault(x => x.Code == nf);
            if (known.Code is null) { known = (164 + _numFmts.Count, nf); _numFmts.Add(known); }
            fmt = known.Id;
        }
        var align = st.Wrap || st.Vertical is not null || st.Horizontal is not null
            ? "<alignment" + (st.Horizontal is { } h ? $" horizontal=\"{h}\"" : "") + (st.Vertical is { } v ? $" vertical=\"{v}\"" : "") + (st.Wrap ? " wrapText=\"1\"" : "") + "/>"
            : "";
        string xf = $"<xf numFmtId=\"{fmt}\" fontId=\"{font}\" fillId=\"{fill}\" borderId=\"{border}\" xfId=\"0\"" +
                    (fmt != 0 ? " applyNumberFormat=\"1\"" : "") + " applyFont=\"1\"" + (fill != 0 ? " applyFill=\"1\"" : "") +
                    (border != 0 ? " applyBorder=\"1\"" : "") + (align.Length > 0 ? $" applyAlignment=\"1\">{align}</xf>" : "/>");
        id = Index(_xfs, xf);
        _styleIds[st] = id;
        return id;
    }

    static string FontXml(XStyle s) =>
        "<font>" + (s.Bold ? "<b/>" : "") + (s.Italic ? "<i/>" : "") + (s.Underline ? "<u/>" : "") +
        $"<sz val=\"{s.Size.ToString(Inv)}\"/><color rgb=\"FF{s.Color}\"/><name val=\"{X(s.Font)}\"/><family val=\"2\"/></font>";

    // ------------------------------------------------------------------ cells
    static readonly DateTime Epoch = new(1899, 12, 30);

    void WriteCell(StringBuilder sb, int row, int col, object? v, XStyle? style)
    {
        // a date with no number format of its own shows as a date and time
        if (v is DateTime && style?.NumberFormat is null) style = (style ?? XStyle.Default) with { NumberFormat = "yyyy-mm-dd hh:mm:ss" };
        int s = StyleId(style);
        string r = XSheet.Ref(row, col);
        string sAttr = s != 0 ? $" s=\"{s}\"" : "";
        switch (v)
        {
            case null:
                if (s != 0) sb.Append($"<c r=\"{r}\"{sAttr}/>");
                return;
            case string str:
                sb.Append($"<c r=\"{r}\"{sAttr} t=\"inlineStr\"><is><t xml:space=\"preserve\">{X(str.Length > 32767 ? str[..32767] : str)}</t></is></c>");
                return;
            case bool b:
                sb.Append($"<c r=\"{r}\"{sAttr} t=\"b\"><v>{(b ? 1 : 0)}</v></c>");
                return;
            case DateTime dt:
                sb.Append($"<c r=\"{r}\"{sAttr}><v>{(dt - Epoch).TotalDays.ToString("R", Inv)}</v></c>");
                return;
            case double d:
                if (double.IsFinite(d)) sb.Append($"<c r=\"{r}\"{sAttr}><v>{d.ToString("R", Inv)}</v></c>");
                else if (s != 0) sb.Append($"<c r=\"{r}\"{sAttr}/>");
                return;
            case float f:
                WriteCell(sb, row, col, (double)f, style);
                return;
            case int or long or short or byte or decimal or uint or ulong:
                sb.Append($"<c r=\"{r}\"{sAttr}><v>{Convert.ToString(v, Inv)}</v></c>");
                return;
            default:
                WriteCell(sb, row, col, v.ToString(), style);
                return;
        }
    }

    string SheetXml(XSheet sh, int sheetIndex, bool hasDrawing)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<sheetPr>" + (sh.TabColor is { } tc ? $"<tabColor rgb=\"FF{tc}\"/>" : "") + "</sheetPr>");
        sb.Append($"<sheetViews><sheetView workbookViewId=\"0\"{(sh.ShowGridLines ? "" : " showGridLines=\"0\"")}{(sheetIndex == 0 ? " tabSelected=\"1\"" : "")}>");
        if (sh.Freeze is { } fz && (fz.Row > 1 || fz.Col > 1))
        {
            int xs = fz.Col - 1, ys = fz.Row - 1;
            string pane = xs > 0 && ys > 0 ? "bottomRight" : ys > 0 ? "bottomLeft" : "topRight";
            sb.Append("<pane" + (xs > 0 ? $" xSplit=\"{xs}\"" : "") + (ys > 0 ? $" ySplit=\"{ys}\"" : "") +
                      $" topLeftCell=\"{XSheet.Ref(fz.Row, fz.Col)}\" activePane=\"{pane}\" state=\"frozen\"/><selection pane=\"{pane}\"/>");
        }
        sb.Append("</sheetView></sheetViews><sheetFormatPr defaultRowHeight=\"15\"/>");
        if (sh.Widths.Count > 0)
        {
            sb.Append("<cols>");
            foreach (var (c, w) in sh.Widths.OrderBy(k => k.Key)) sb.Append($"<col min=\"{c}\" max=\"{c}\" width=\"{w.ToString(Inv)}\" customWidth=\"1\"/>");
            sb.Append("</cols>");
        }
        sb.Append("<sheetData>");
        var rowsWithContent = new SortedSet<int>(sh.Cells.Keys);
        foreach (var h in sh.Heights.Keys) rowsWithContent.Add(h);
        int blockStart = sh.Block?.StartRow ?? int.MaxValue, blockEnd = sh.Block is { } bl ? bl.StartRow + bl.Rows.Count - 1 : int.MinValue;
        void Row(int r)
        {
            sb.Append($"<row r=\"{r}\"" + (sh.Heights.TryGetValue(r, out var ht) ? $" ht=\"{ht.ToString(Inv)}\" customHeight=\"1\"" : "") + ">");
            var cells = new SortedDictionary<int, (object?, XStyle?)>();
            if (r >= blockStart && r <= blockEnd)
            {
                var (_, rows, styles) = sh.Block!.Value;
                var vals = rows[r - blockStart];
                for (int c = 0; c < vals.Length; c++) cells[c + 1] = (vals[c], c < styles.Length ? styles[c] : null);
            }
            if (sh.Cells.TryGetValue(r, out var sc)) foreach (var (c, cell) in sc) cells[c] = (cell.Value, cell.Style);
            foreach (var (c, (v, st)) in cells) WriteCell(sb, r, c, v, st);
            sb.Append("</row>");
        }
        var sparse = rowsWithContent.Where(r => r < blockStart || r > blockEnd).ToList();
        int si = 0;
        foreach (var r in sparse.TakeWhile(r => r < blockStart)) { Row(r); si++; }
        if (sh.Block is not null) for (int r = blockStart; r <= blockEnd; r++) Row(r);
        for (; si < sparse.Count; si++) Row(sparse[si]);
        sb.Append("</sheetData>");
        if (sh.AutoFilter is { } af) sb.Append($"<autoFilter ref=\"{af}\"/>");
        if (sh.Merges.Count > 0)
        {
            sb.Append($"<mergeCells count=\"{sh.Merges.Count}\">");
            foreach (var m in sh.Merges) sb.Append($"<mergeCell ref=\"{m}\"/>");
            sb.Append("</mergeCells>");
        }
        int prio = 1;
        foreach (var (range, color, min, max) in sh.DataBars)
        {
            string Cfvo(double? v, string def) => v is { } x ? $"<cfvo type=\"num\" val=\"{x.ToString(Inv)}\"/>" : $"<cfvo type=\"{def}\"/>";
            sb.Append($"<conditionalFormatting sqref=\"{range}\"><cfRule type=\"dataBar\" priority=\"{prio++}\"><dataBar>{Cfvo(min, "min")}{Cfvo(max, "max")}<color rgb=\"FF{color}\"/></dataBar></cfRule></conditionalFormatting>");
        }
        if (sh.Links.Count > 0)
        {
            sb.Append("<hyperlinks>");
            foreach (var (rf, loc) in sh.Links) sb.Append($"<hyperlink ref=\"{rf}\" location=\"{X(loc.TrimStart('#'))}\" display=\"{X(loc.TrimStart('#'))}\"/>");
            sb.Append("</hyperlinks>");
        }
        sb.Append("<pageMargins left=\"0.7\" right=\"0.7\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/>");
        if (hasDrawing) sb.Append("<drawing r:id=\"rIdDrawing\"/>");
        return sb.Append("</worksheet>").ToString();
    }

    // ------------------------------------------------------------------ package
    public byte[] ToBytes()
    {
        StyleId(XStyle.Default);
        // chart data on a hidden sheet, one block of columns per chart
        var charts = _sheets.SelectMany(s => s.Charts.Select(c => c.Chart)).ToList();
        XSheet? data = null;
        var offsets = new Dictionary<ChartSpec, int>(ReferenceEqualityComparer.Instance);
        if (charts.Count > 0)
        {
            data = AddSheet("Chart data");
            data.Hidden = true;
            int col = 1;
            foreach (var ch in charts)
            {
                offsets[ch] = col - 1;
                foreach (var (head, vals) in ch.DataColumns())
                {
                    data.Set(1, col, head, new XStyle { Bold = true });
                    for (int i = 0; i < vals.Count; i++) data.Set(i + 2, col, vals[i]);
                    col++;
                }
                col++;
            }
        }
        try
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                void Add(string path, string content)
                {
                    var e = zip.CreateEntry(path, CompressionLevel.Optimal);
                    e.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                    w.Write(content);
                }
                var ct = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                    "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>" +
                    "<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/>");
                var wbRels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                var wb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><bookViews><workbookView activeTab=\"0\"/></bookViews><sheets>");
                int chartNo = 0, drawingNo = 0;
                for (int i = 0; i < _sheets.Count; i++)
                {
                    var sh = _sheets[i];
                    int n = i + 1;
                    bool drawing = sh.Charts.Count > 0;
                    ct.Append($"<Override PartName=\"/xl/worksheets/sheet{n}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
                    wbRels.Append($"<Relationship Id=\"rId{n}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>");
                    wb.Append($"<sheet name=\"{X(sh.Name)}\" sheetId=\"{n}\"{(sh.Hidden ? " state=\"hidden\"" : "")} r:id=\"rId{n}\"/>");
                    Add($"xl/worksheets/sheet{n}.xml", SheetXml(sh, i, drawing));
                    if (!drawing) continue;
                    drawingNo++;
                    Add($"xl/worksheets/_rels/sheet{n}.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                        $"<Relationship Id=\"rIdDrawing\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing\" Target=\"../drawings/drawing{drawingNo}.xml\"/></Relationships>");
                    ct.Append($"<Override PartName=\"/xl/drawings/drawing{drawingNo}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>");
                    var dr = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">");
                    var drRels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                    int k = 0;
                    foreach (var (chart, row, col, w, h) in sh.Charts)
                    {
                        chartNo++; k++;
                        long cx = w * 9525L, cy = h * 9525L;
                        dr.Append($"<xdr:oneCellAnchor><xdr:from><xdr:col>{col - 1}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>{row - 1}</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:ext cx=\"{cx}\" cy=\"{cy}\"/>" +
                                  $"<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"{k + 1}\" name=\"Chart {k}\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>" +
                                  "<xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">" +
                                  $"<c:chart r:id=\"rIdC{k}\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:oneCellAnchor>");
                        drRels.Append($"<Relationship Id=\"rIdC{k}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart\" Target=\"../charts/chart{chartNo}.xml\"/>");
                        ct.Append($"<Override PartName=\"/xl/charts/chart{chartNo}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.chart+xml\"/>");
                        Add($"xl/charts/chart{chartNo}.xml", chart.ToXml(data!.Name, offsets[chart]));
                    }
                    Add($"xl/drawings/drawing{drawingNo}.xml", dr.Append("</xdr:wsDr>").ToString());
                    Add($"xl/drawings/_rels/drawing{drawingNo}.xml.rels", drRels.Append("</Relationships>").ToString());
                }
                wb.Append("</sheets></workbook>");
                wbRels.Append($"<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
                Add("xl/workbook.xml", wb.ToString());
                Add("xl/_rels/workbook.xml.rels", wbRels.ToString());
                Add("xl/styles.xml", StylesXml());
                Add("[Content_Types].xml", ct.Append("</Types>").ToString());
                Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
                    "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/></Relationships>");
                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                Add("docProps/core.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                    $"<dc:creator>Titanium Analytics</dc:creator><dcterms:created xsi:type=\"dcterms:W3CDTF\">{now}</dcterms:created><dcterms:modified xsi:type=\"dcterms:W3CDTF\">{now}</dcterms:modified></cp:coreProperties>");
                Add("docProps/app.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>Titanium Analytics</Application></Properties>");
            }
            return ms.ToArray();
        }
        finally
        {
            if (data is not null) _sheets.Remove(data);
        }
    }

    string StylesXml()
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        if (_numFmts.Count > 0)
        {
            sb.Append($"<numFmts count=\"{_numFmts.Count}\">");
            foreach (var (id, code) in _numFmts) sb.Append($"<numFmt numFmtId=\"{id}\" formatCode=\"{X(code)}\"/>");
            sb.Append("</numFmts>");
        }
        sb.Append($"<fonts count=\"{_fonts.Count}\">").AppendJoin("", _fonts).Append("</fonts>");
        sb.Append($"<fills count=\"{_fills.Count}\">").AppendJoin("", _fills).Append("</fills>");
        sb.Append($"<borders count=\"{_borders.Count}\">").AppendJoin("", _borders).Append("</borders>");
        sb.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
        sb.Append($"<cellXfs count=\"{_xfs.Count}\">").AppendJoin("", _xfs).Append("</cellXfs>");
        sb.Append("<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles><dxfs count=\"0\"/><tableStyles count=\"0\"/></styleSheet>");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ print view
    /// <summary>The printable HTML of the workbook (print_view.xlsx_to_html): every visible sheet as a table, charts as SVG, at most maxRows rows a sheet.</summary>
    public string ToHtml(string title, int maxRows = 400)
    {
        var sb = new StringBuilder();
        foreach (var sh in _sheets.Where(s => !s.Hidden))
        {
            sb.Append($"<div class='sheet'><div class='sheet-name'>{System.Net.WebUtility.HtmlEncode(sh.Name)}</div>");
            int lastRow = Math.Max(sh.Cells.Keys.DefaultIfEmpty(0).Max(), sh.Block is { } b ? b.StartRow + b.Rows.Count - 1 : 0);
            int last = Math.Min(lastRow, maxRows);
            var rows = new List<List<string>>();
            int blockStart = sh.Block?.StartRow ?? int.MaxValue;
            for (int r = 1; r <= last; r++)
            {
                var cells = new SortedDictionary<int, (object?, XStyle?)>();
                if (sh.Block is { } bl && r >= blockStart && r < blockStart + bl.Rows.Count)
                {
                    var vals = bl.Rows[r - blockStart];
                    for (int c = 0; c < vals.Length; c++) cells[c + 1] = (vals[c], c < bl.Styles.Length ? bl.Styles[c] : null);
                }
                if (sh.Cells.TryGetValue(r, out var sc)) foreach (var (c, cell) in sc) cells[c] = (cell.Value, cell.Style);
                if (cells.Count == 0) continue;
                int maxC = cells.Keys.Max();
                var tds = new List<string>();
                for (int c = 1; c <= maxC; c++)
                {
                    if (!cells.TryGetValue(c, out var cv)) { tds.Add("<td></td>"); continue; }
                    var (v, st) = cv;
                    string t = System.Net.WebUtility.HtmlEncode(CellText(v, st?.NumberFormat));
                    if (st?.Bold == true && t.Length > 0) t = $"<b>{t}</b>";
                    string style = st?.Fill is { } f && f != "FFFFFF" && f != "000000" ? $" style='background:#{f}'" : "";
                    tds.Add($"<td{style}>{t}</td>");
                }
                while (tds.Count > 0 && tds[^1] == "<td></td>") tds.RemoveAt(tds.Count - 1);
                if (tds.Count > 0) rows.Add(tds);
            }
            if (rows.Count > 0)
            {
                int width = rows.Max(r => r.Count);
                sb.Append("<table>");
                foreach (var r in rows) sb.Append("<tr>").AppendJoin("", r).Append(string.Concat(Enumerable.Repeat("<td></td>", width - r.Count))).Append("</tr>");
                sb.Append("</table>");
            }
            if (lastRow > maxRows) sb.Append($"<p class='note'>Only the first {maxRows} of {lastRow} rows are shown here; the file has them all.</p>");
            foreach (var (chart, _, _, _, _) in sh.Charts) sb.Append("<div class='chart'>").Append(ChartSvg.Render(chart)).Append("</div>");
            sb.Append("</div>");
        }
        return PrintPage.Wrap(title, sb.ToString());
    }

    /// <summary>print_view._cell_text: how a cell reads on paper.</summary>
    static string CellText(object? v, string? fmt)
    {
        fmt ??= "";
        switch (v)
        {
            case null: return "";
            case bool b: return b ? "TRUE" : "FALSE";
            case DateTime dt: return dt.TimeOfDay == TimeSpan.Zero && !fmt.Contains('h') ? dt.ToString("yyyy-MM-dd", Inv) : dt.ToString("yyyy-MM-dd HH:mm", Inv);
            case double d when fmt.Contains('%'):
                int dec = fmt.Contains('.') ? fmt.Split('.')[1].Count(ch => ch == '0') : 0;
                return (d * 100).ToString("F" + dec, Inv) + "%";
            case double d: return Math.Abs(d) < 1e6 ? d.ToString("N2", Inv) : d.ToString("N0", Inv);
            case float f: return CellText((double)f, fmt);
            case int or long: { long l = Convert.ToInt64(v, Inv); return Math.Abs(l) >= 10000 ? l.ToString("N0", Inv) : l.ToString(Inv); }
            default: return v.ToString() ?? "";
        }
    }
}
