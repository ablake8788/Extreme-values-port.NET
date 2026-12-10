using System.Globalization;
using System.Security;
using System.Text;

namespace TitaniumAnalytics.Reports.Ooxml;

public enum ChartKind { Line, Column, BarHorizontal, TimeScatter }

/// <summary>One series of a chart. For TimeScatter, X holds the times.</summary>
public sealed record ChartSeries
{
    public required string Name { get; init; }
    public required IReadOnlyList<double?> Values { get; init; }
    public IReadOnlyList<double>? X { get; init; }
    public string Color { get; init; } = "2A78D6";
    public bool Markers { get; init; }
    public double LineWidthPt { get; init; } = 1.5;
    public bool Dashed { get; init; }
    /// <summary>Per-point colours (bar charts), null = the series colour.</summary>
    public IReadOnlyList<string>? PointColors { get; init; }
    public bool SecondaryAxis { get; init; }
    /// <summary>false = no legend entry (the second site's limit lines share the first one's).</summary>
    public bool InLegend { get; init; } = true;
}

/// <summary>A native Office chart (DrawingML chartSpace) - rendered by Word / Excel, editable there.</summary>
public sealed record ChartSpec
{
    public ChartKind Kind { get; init; } = ChartKind.Line;
    public string Title { get; init; } = "";
    public IReadOnlyList<string> Categories { get; init; } = [];
    public List<ChartSeries> Series { get; init; } = [];
    public string? ValueAxisTitle { get; init; }
    public string? SecondaryAxisTitle { get; init; }
    public bool Legend { get; init; } = true;
    public bool DataLabels { get; init; }
    public string DataLabelFormat { get; init; } = "0.00";
    public string DateFormat { get; init; } = "mmm d";
    /// <summary>TimeScatter: X are OLE automation dates (DateTime.ToOADate) - else plain numbers (row numbers).</summary>
    public bool XIsDate { get; init; } = true;
    /// <summary>Fixed axis ranges (TimeScatter); null = Office chooses.</summary>
    public (double Min, double Max)? XRange { get; init; }
    public (double Min, double Max)? YRange { get; init; }
    public (double Min, double Max)? Y2Range { get; init; }
    public string LegendPosition { get; init; } = "t";
    /// <summary>Column / bar charts: series stacked on each other.</summary>
    public bool Stacked { get; init; }
    /// <summary>Value axis number format (e.g. 0% for shares).</summary>
    public string ValueFormat { get; init; } = "General";
    public double WidthIn { get; init; } = 6.3;
    public double HeightIn { get; init; } = 2.8;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string E(string s) => SecurityElement.Escape(s) ?? "";
    static string Num(double v) => v.ToString("R", Inv);

    static string Rich(string text, int sz, bool bold) =>
        $"<c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"{sz}\" b=\"{(bold ? 1 : 0)}\"/></a:pPr>" +
        $"<a:r><a:rPr lang=\"en-US\" sz=\"{sz}\" b=\"{(bold ? 1 : 0)}\"/><a:t>{E(text)}</a:t></a:r></a:p></c:rich></c:tx>";

    static string TxPr(int sz, string? color = null) =>
        $"<c:txPr><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"{sz}\">" +
        (color is null ? "" : $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>") +
        "</a:defRPr></a:pPr><a:endParaRPr lang=\"en-US\"/></a:p></c:txPr>";

    string _sheet = "Sheet1";
    int _off;

    /// <summary>Column letters of a 0-based column number (0 = A).</summary>
    public static string Letters(int c)
    {
        var s = "";
        for (c++; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s;
        return s;
    }

    string Ref(string col, int n) => $"{(_sheet.All(char.IsLetterOrDigit) ? _sheet : "'" + _sheet.Replace("'", "''") + "'")}!${col}$2:${col}${Math.Max(n, 1) + 1}";

    string StrCache(string col, IReadOnlyList<string> items)
    {
        var sb = new StringBuilder($"<c:strRef><c:f>{E(Ref(col, items.Count))}</c:f><c:strCache><c:ptCount val=\"{items.Count}\"/>");
        for (int i = 0; i < items.Count; i++) sb.Append($"<c:pt idx=\"{i}\"><c:v>{E(items[i])}</c:v></c:pt>");
        return sb.Append("</c:strCache></c:strRef>").ToString();
    }

    string NumCache(string col, IReadOnlyList<double?> v, string fmt = "General")
    {
        var sb = new StringBuilder($"<c:numRef><c:f>{E(Ref(col, v.Count))}</c:f><c:numCache><c:formatCode>{E(fmt)}</c:formatCode><c:ptCount val=\"{v.Count}\"/>");
        for (int i = 0; i < v.Count; i++)
            if (v[i] is { } x && double.IsFinite(x)) sb.Append($"<c:pt idx=\"{i}\"><c:v>{Num(x)}</c:v></c:pt>");
        return sb.Append("</c:numCache></c:numRef>").ToString();
    }

    // category charts: A = categories, then one column per series; scatter: an x and a y column per series
    string Cat => Letters(_off);
    string Col(int k) => Letters(_off + 1 + k);
    string ScX(int k) => Letters(_off + 2 * k);
    string ScY(int k) => Letters(_off + 2 * k + 1);

    /// <summary>Order the scatter series are written in (primary axis first).</summary>
    List<ChartSeries> ScatterOrder => Series.Where(x => !x.SecondaryAxis).Concat(Series.Where(x => x.SecondaryAxis)).ToList();

    /// <summary>The chart's data as columns (header, values), in the layout the chart's references use,
    /// for an Excel file that keeps the data on a sheet.</summary>
    public List<(string Header, List<object?> Values)> DataColumns()
    {
        var cols = new List<(string, List<object?>)>();
        if (Kind == ChartKind.TimeScatter)
            foreach (var s in ScatterOrder)
            {
                cols.Add((s.Name + " (x)", s.X!.Select(x => (object?)(XIsDate ? DateTime.FromOADate(x) : x)).ToList()));
                cols.Add((s.Name, s.Values.Select(v => (object?)v).ToList()));
            }
        else
        {
            cols.Add(("Category", Categories.Select(c => (object?)c).ToList()));
            foreach (var s in Kind == ChartKind.Line ? Series.Where(x => !x.SecondaryAxis).ToList() : Series)
                cols.Add((s.Name, s.Values.Select(v => (object?)v).ToList()));
        }
        return cols;
    }

    string Line(ChartSeries s) =>
        $"<a:ln w=\"{(int)(s.LineWidthPt * 12700)}\" cap=\"rnd\"><a:solidFill><a:srgbClr val=\"{s.Color}\"/></a:solidFill>" +
        (s.Dashed ? "<a:prstDash val=\"dash\"/>" : "") + "<a:round/></a:ln>";

    /// <summary>The chart part (word/charts/chartN.xml or xl/charts/chartN.xml).</summary>
    public string ToXml(string dataSheet = "Sheet1", int dataColumnOffset = 0)
    {
        _sheet = dataSheet; _off = dataColumnOffset;
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<c:roundedCorners val=\"0\"/><c:chart>");
        if (Title.Length > 0) sb.Append($"<c:title>{Rich(Title, 1100, true)}<c:overlay val=\"0\"/></c:title><c:autoTitleDeleted val=\"0\"/>");
        else sb.Append("<c:autoTitleDeleted val=\"1\"/>");
        sb.Append("<c:plotArea><c:layout/>");
        bool secondary = Series.Any(s => s.SecondaryAxis);
        switch (Kind)
        {
            case ChartKind.Line: AppendLine(sb, Series.Where(s => !s.SecondaryAxis).ToList(), 101, 102); break;
            case ChartKind.Column: case ChartKind.BarHorizontal: AppendBar(sb); break;
            case ChartKind.TimeScatter:
                AppendScatter(sb, Series.Where(s => !s.SecondaryAxis).ToList(), 101, 102, 0);
                if (secondary) AppendScatter(sb, Series.Where(s => s.SecondaryAxis).ToList(), 103, 104, Series.Count(s => !s.SecondaryAxis));
                break;
        }
        if (Kind == ChartKind.TimeScatter)
        {
            sb.Append(ValAx(101, 102, "b", null, gridlines: false, date: XIsDate, deleted: false, crosses: "min", range: XRange));
            sb.Append(ValAx(102, 101, "l", ValueAxisTitle, gridlines: true, date: false, deleted: false, crosses: "min", range: YRange));
            if (secondary)
            {
                sb.Append(ValAx(103, 104, "b", null, gridlines: false, date: XIsDate, deleted: true, crosses: "autoZero", range: XRange));
                sb.Append(ValAx(104, 103, "r", SecondaryAxisTitle, gridlines: false, date: false, deleted: false, crosses: "max", color: "FF1A1A", range: Y2Range));
            }
        }
        else
        {
            bool horiz = Kind == ChartKind.BarHorizontal;
            sb.Append($"<c:catAx><c:axId val=\"101\"/><c:scaling><c:orientation val=\"{(horiz ? "maxMin" : "minMax")}\"/></c:scaling><c:delete val=\"0\"/>" +
                      $"<c:axPos val=\"{(horiz ? "l" : "b")}\"/><c:numFmt formatCode=\"General\" sourceLinked=\"0\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/>" +
                      $"<c:tickLblPos val=\"nextTo\"/>{TxPr(800)}<c:crossAx val=\"102\"/><c:crosses val=\"autoZero\"/><c:auto val=\"1\"/><c:lblAlgn val=\"ctr\"/><c:lblOffset val=\"100\"/><c:noMultiLvlLbl val=\"0\"/></c:catAx>");
            bool zero = Kind != ChartKind.Line && Series.SelectMany(x => x.Values).All(v => v is null || v >= 0);   // bars start at 0, as matplotlib draws them
            sb.Append($"<c:valAx><c:axId val=\"102\"/><c:scaling><c:orientation val=\"minMax\"/>{(YRange is not null ? Range(YRange) : zero ? "<c:min val=\"0\"/>" : "")}</c:scaling><c:delete val=\"0\"/><c:axPos val=\"{(horiz ? "b" : "l")}\"/>" +
                      "<c:majorGridlines><c:spPr><a:ln w=\"6350\"><a:solidFill><a:srgbClr val=\"E6E6E6\"/></a:solidFill></a:ln></c:spPr></c:majorGridlines>" +
                      (ValueAxisTitle is { Length: > 0 } vt ? $"<c:title>{Rich(vt, 800, false)}<c:overlay val=\"0\"/></c:title>" : "") +
                      $"<c:numFmt formatCode=\"{E(ValueFormat)}\" sourceLinked=\"0\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"nextTo\"/>{TxPr(800)}" +
                      $"<c:crossAx val=\"101\"/><c:crosses val=\"{(horiz ? "max" : "autoZero")}\"/><c:crossBetween val=\"between\"/></c:valAx>");
        }
        sb.Append("<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr></c:plotArea>");
        if (Legend && Series.Count(x => x.InLegend) > 1)
        {
            sb.Append($"<c:legend><c:legendPos val=\"{LegendPosition}\"/>");
            // legend entries go by series index (idx), which follows the order the chart groups write them in
            var order = Kind == ChartKind.TimeScatter ? Series.Where(x => !x.SecondaryAxis).Concat(Series.Where(x => x.SecondaryAxis)).ToList()
                      : Kind == ChartKind.Line ? Series.Where(x => !x.SecondaryAxis).ToList() : Series;
            for (int i = 0; i < order.Count; i++)
                if (!order[i].InLegend) sb.Append($"<c:legendEntry><c:idx val=\"{i}\"/><c:delete val=\"1\"/></c:legendEntry>");
            sb.Append($"<c:overlay val=\"0\"/>{TxPr(800)}</c:legend>");
        }
        sb.Append("<c:plotVisOnly val=\"1\"/><c:dispBlanksAs val=\"gap\"/></c:chart>");
        sb.Append("<c:spPr><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:ln><a:noFill/></a:ln></c:spPr>");
        sb.Append($"<c:txPr><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"800\"><a:latin typeface=\"Calibri\"/></a:defRPr></a:pPr><a:endParaRPr lang=\"en-US\"/></a:p></c:txPr>");
        sb.Append("</c:chartSpace>");
        return sb.ToString();
    }

    static string Range((double Min, double Max)? r) => r is { } v ? $"<c:max val=\"{Num(v.Max)}\"/><c:min val=\"{Num(v.Min)}\"/>" : "";

    string ValAx(int id, int cross, string pos, string? title, bool gridlines, bool date, bool deleted, string crosses, string? color = null, (double Min, double Max)? range = null) =>
        $"<c:valAx><c:axId val=\"{id}\"/><c:scaling><c:orientation val=\"minMax\"/>{Range(range)}</c:scaling><c:delete val=\"{(deleted ? 1 : 0)}\"/><c:axPos val=\"{pos}\"/>" +
        (gridlines ? "<c:majorGridlines><c:spPr><a:ln w=\"6350\"><a:solidFill><a:srgbClr val=\"E6E6E6\"/></a:solidFill></a:ln></c:spPr></c:majorGridlines>" : "") +
        (title is { Length: > 0 } ? $"<c:title>{Rich(title, 800, false)}<c:overlay val=\"0\"/></c:title>" : "") +
        $"<c:numFmt formatCode=\"{(date ? E(DateFormat) : "General")}\" sourceLinked=\"0\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/>" +
        $"<c:tickLblPos val=\"nextTo\"/>{TxPr(800, color)}<c:crossAx val=\"{cross}\"/><c:crosses val=\"{crosses}\"/><c:crossBetween val=\"midCat\"/></c:valAx>";

    void AppendLine(StringBuilder sb, List<ChartSeries> series, int catAx, int valAx)
    {
        sb.Append("<c:lineChart><c:grouping val=\"standard\"/><c:varyColors val=\"0\"/>");
        for (int k = 0; k < series.Count; k++)
        {
            var s = series[k];
            sb.Append($"<c:ser><c:idx val=\"{k}\"/><c:order val=\"{k}\"/><c:tx><c:v>{E(s.Name)}</c:v></c:tx><c:spPr>{Line(s)}</c:spPr>");
            sb.Append(s.Markers
                ? $"<c:marker><c:symbol val=\"circle\"/><c:size val=\"{(Kind == ChartKind.TimeScatter ? 3 : 4)}\"/><c:spPr><a:solidFill><a:srgbClr val=\"{s.Color}\"/></a:solidFill><a:ln><a:noFill/></a:ln></c:spPr></c:marker>"
                : "<c:marker><c:symbol val=\"none\"/></c:marker>");
            sb.Append($"<c:cat>{StrCache(Cat, Categories)}</c:cat><c:val>{NumCache(Col(k), s.Values)}</c:val><c:smooth val=\"0\"/></c:ser>");
        }
        sb.Append($"<c:marker val=\"1\"/><c:axId val=\"{catAx}\"/><c:axId val=\"{valAx}\"/></c:lineChart>");
    }

    void AppendBar(StringBuilder sb)
    {
        sb.Append($"<c:barChart><c:barDir val=\"{(Kind == ChartKind.BarHorizontal ? "bar" : "col")}\"/><c:grouping val=\"{(Stacked ? "stacked" : "clustered")}\"/><c:varyColors val=\"0\"/>");
        for (int k = 0; k < Series.Count; k++)
        {
            var s = Series[k];
            sb.Append($"<c:ser><c:idx val=\"{k}\"/><c:order val=\"{k}\"/><c:tx><c:v>{E(s.Name)}</c:v></c:tx>");
            sb.Append($"<c:spPr><a:solidFill><a:srgbClr val=\"{s.Color}\"/></a:solidFill></c:spPr><c:invertIfNegative val=\"0\"/>");
            if (s.PointColors is { } pc)
                for (int i = 0; i < pc.Count; i++)
                    sb.Append($"<c:dPt><c:idx val=\"{i}\"/><c:invertIfNegative val=\"0\"/><c:bubble3D val=\"0\"/><c:spPr><a:solidFill><a:srgbClr val=\"{pc[i]}\"/></a:solidFill></c:spPr></c:dPt>");
            if (DataLabels)
                sb.Append($"<c:dLbls><c:numFmt formatCode=\"{E(DataLabelFormat)}\" sourceLinked=\"0\"/><c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>{TxPr(800)}" +
                          "<c:dLblPos val=\"outEnd\"/><c:showLegendKey val=\"0\"/><c:showVal val=\"1\"/><c:showCatName val=\"0\"/><c:showSerName val=\"0\"/><c:showPercent val=\"0\"/><c:showBubbleSize val=\"0\"/></c:dLbls>");
            sb.Append($"<c:cat>{StrCache(Cat, Categories)}</c:cat><c:val>{NumCache(Col(k), s.Values)}</c:val></c:ser>");
        }
        sb.Append("<c:gapWidth val=\"60\"/>" + (Stacked ? "<c:overlap val=\"100\"/>" : "") + "<c:axId val=\"101\"/><c:axId val=\"102\"/></c:barChart>");
    }

    void AppendScatter(StringBuilder sb, List<ChartSeries> series, int xAx, int yAx, int idx0)
    {
        sb.Append("<c:scatterChart><c:scatterStyle val=\"lineMarker\"/><c:varyColors val=\"0\"/>");
        for (int k = 0; k < series.Count; k++)
        {
            var s = series[k];
            var x = s.X!.Select(t => (double?)t).ToList();
            // markers only (extreme points): no line; otherwise a line without markers
            string spPr = s.Markers ? "<a:ln w=\"25400\"><a:noFill/></a:ln>" : Line(s);
            sb.Append($"<c:ser><c:idx val=\"{idx0 + k}\"/><c:order val=\"{idx0 + k}\"/><c:tx><c:v>{E(s.Name)}</c:v></c:tx><c:spPr>{spPr}</c:spPr>");
            sb.Append(s.Markers
                ? $"<c:marker><c:symbol val=\"circle\"/><c:size val=\"{(Kind == ChartKind.TimeScatter ? 3 : 4)}\"/><c:spPr><a:solidFill><a:srgbClr val=\"{s.Color}\"/></a:solidFill><a:ln><a:noFill/></a:ln></c:spPr></c:marker>"
                : "<c:marker><c:symbol val=\"none\"/></c:marker>");
            sb.Append($"<c:xVal>{NumCache(ScX(idx0 + k), x, XIsDate ? "m/d/yyyy h:mm" : "General")}</c:xVal><c:yVal>{NumCache(ScY(idx0 + k), s.Values)}</c:yVal><c:smooth val=\"0\"/></c:ser>");
        }
        sb.Append($"<c:axId val=\"{xAx}\"/><c:axId val=\"{yAx}\"/></c:scatterChart>");
    }
}
