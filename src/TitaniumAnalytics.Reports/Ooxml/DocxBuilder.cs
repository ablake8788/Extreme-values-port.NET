using System.IO.Compression;
using System.Net;
using System.Security;
using System.Text;

namespace TitaniumAnalytics.Reports.Ooxml;

/// <summary>
/// Word (.docx) report writer - the C# twin of report_docx.Builder in the Python app.
/// Writes WordprocessingML directly (no NuGet). Charts are native Word charts.
/// It also keeps an HTML copy of every block, so the Print button can show the report
/// (charts drawn as SVG) without converting the .docx.
/// </summary>
public sealed class DocxBuilder
{
    public const string Graphite = "1F2A33", Muted = "5D6975", Blue = "2F6FED", LineColor = "D5DBE1";
    public const string HeaderFill = "EDF0F3", FirstColFill = "F6F8F9";
    public static readonly IReadOnlyDictionary<string, string> PriorityFill =
        new Dictionary<string, string> { ["high"] = "FCE8E6", ["medium"] = "FEF7E0", ["low"] = "F1F3F4" };

    readonly StringBuilder _body = new();
    readonly StringBuilder _html = new();
    readonly List<ChartSpec> _charts = [];
    string _footer = "";
    bool _listOpen;
    readonly double _marginLR, _marginTB;

    /// <summary>Letter page; margins in inches (report_docx: 1 / 0.875, stat_report_files: 0.9 / 0.8).</summary>
    public DocxBuilder(double marginLeftRight = 1, double marginTopBottom = 0.875)
    {
        _marginLR = marginLeftRight; _marginTB = marginTopBottom;
    }

    /// <summary>Width of the text column in inches.</summary>
    public double TextWidthIn => 8.5 - 2 * _marginLR;

    static string X(string? s) => SecurityElement.Escape(s ?? "") ?? "";
    static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
    static int HalfPt(double pt) => (int)Math.Round(pt * 2);
    static int Twips(double inches) => (int)Math.Round(inches * 1440);

    // ------------------------------------------------------------------ runs and paragraphs
    public sealed record Run(string Text, bool Bold = false, double Size = 10.5, string? Color = null, bool Italic = false, string? Font = null);

    /// <summary>Markdown inline marks (**bold**, `code`) as runs (stat_report_files._add_inline).</summary>
    public static List<Run> Inline(string text, double size = 10.5, string? color = null, bool bold = false, bool italic = false)
    {
        var outList = new List<Run>();
        foreach (var part in System.Text.RegularExpressions.Regex.Split(text, @"(\*\*[^*]+\*\*|`[^`]+`)"))
        {
            if (part.Length == 0) continue;
            if (part.Length > 4 && part.StartsWith("**") && part.EndsWith("**")) outList.Add(new Run(part[2..^2], true, size, color, italic));
            else if (part.Length > 2 && part.StartsWith('`') && part.EndsWith('`')) outList.Add(new Run(part[1..^1], bold, size, color, italic, "Consolas"));
            else outList.Add(new Run(part, bold, size, color, italic));
        }
        return outList;
    }

    static string RunXml(Run r)
    {
        var rpr = new StringBuilder("<w:rPr>");
        if (r.Font is { } f) rpr.Append($"<w:rFonts w:ascii=\"{X(f)}\" w:hAnsi=\"{X(f)}\" w:cs=\"{X(f)}\"/>");
        if (r.Bold) rpr.Append("<w:b/><w:bCs/>");
        if (r.Italic) rpr.Append("<w:i/><w:iCs/>");
        if (r.Color is { } c) rpr.Append($"<w:color w:val=\"{c}\"/>");
        rpr.Append($"<w:sz w:val=\"{HalfPt(r.Size)}\"/><w:szCs w:val=\"{HalfPt(r.Size)}\"/></w:rPr>");
        var sb = new StringBuilder();
        var lines = r.Text.Replace("\r", "").Split('\n');
        sb.Append("<w:r>").Append(rpr);
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) sb.Append("<w:br/>");
            if (lines[i].Length > 0) sb.Append($"<w:t xml:space=\"preserve\">{X(lines[i])}</w:t>");
        }
        return sb.Append("</w:r>").ToString();
    }

    static string RunHtml(Run r)
    {
        var t = H(r.Text).Replace("\n", "<br>");
        if (t.Length == 0) return "";
        if (r.Bold) t = $"<b>{t}</b>";
        if (r.Italic) t = $"<i>{t}</i>";
        if (r.Font == "Consolas") t = $"<code>{t}</code>";
        if (r.Color is { } c && c != Graphite) t = $"<span style='color:#{c}'>{t}</span>";
        return t;
    }

    void CloseList()
    {
        if (_listOpen) { _html.Append("</ul>"); _listOpen = false; }
    }

    /// <summary>A paragraph of runs. pPr is extra paragraph properties (inside w:pPr).</summary>
    public void Paragraph(IEnumerable<Run> runs, string? style = null, string pPr = "", string htmlTag = "p")
    {
        var list = runs.Where(r => r.Text.Length > 0).ToList();
        _body.Append("<w:p><w:pPr>");
        if (style is not null) _body.Append($"<w:pStyle w:val=\"{style}\"/>");
        _body.Append(pPr).Append("</w:pPr>");
        foreach (var r in list) _body.Append(RunXml(r));
        _body.Append("</w:p>");
        if (htmlTag == "li")
        {
            if (!_listOpen) { _html.Append("<ul>"); _listOpen = true; }
            _html.Append("<li>").Append(string.Concat(list.Select(RunHtml))).Append("</li>");
            return;
        }
        CloseList();
        if (list.Count == 0) return;
        _html.Append($"<{htmlTag}>").Append(string.Concat(list.Select(RunHtml))).Append($"</{htmlTag.Split(' ')[0]}>");
    }

    public void P(string text = "", string? boldLead = null, double size = 10.5, string? color = null, bool italic = false)
    {
        var runs = new List<Run>();
        if (!string.IsNullOrEmpty(boldLead)) runs.Add(new Run(boldLead, Bold: true, Size: size));
        if (text.Length > 0) runs.Add(new Run(text, Size: size, Color: color, Italic: italic));
        Paragraph(runs);
    }

    /// <summary>"Titanium Analytics" line, the big title with its subtitle, the info line with a blue rule under it.</summary>
    public void TitleBlock(string title, string subtitle, string info, double infoSize = 10)
    {
        P("Titanium Analytics", size: 11, color: Muted);
        _body.Append("<w:p><w:pPr/>").Append(RunXml(new Run(title, Bold: true, Size: 20, Color: subtitle.Length == 0 ? Graphite : null)));
        if (subtitle.Length > 0) _body.Append(RunXml(new Run("\n" + subtitle, Size: 12, Color: Muted)));
        _body.Append("</w:p>");
        CloseList();
        _html.Append($"<div class='title'>{H(title)}</div>" + (subtitle.Length > 0 ? $"<p class='sub'>{H(subtitle)}</p>" : ""));
        _body.Append($"<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"12\" w:space=\"6\" w:color=\"{Blue}\"/></w:pBdr></w:pPr>")
             .Append(RunXml(new Run(info, Size: infoSize, Color: Muted))).Append("</w:p>");
        _html.Append($"<p class='info'>{H(info)}</p>");
    }

    /// <summary>A thin grey line across the page (Markdown "---").</summary>
    public void Rule()
    {
        CloseList();
        _body.Append($"<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"{LineColor}\"/></w:pBdr><w:spacing w:after=\"80\"/></w:pPr></w:p>");
        _html.Append("<hr style='border:0;border-top:1px solid #D5DBE1'>");
    }

    /// <summary>A paragraph with its own spacing (points) and html tag.</summary>
    public void Para(IEnumerable<Run> runs, double? spaceBeforePt = null, double? spaceAfterPt = null, string htmlTag = "p", bool center = false, bool keepNext = false)
    {
        var sp = keepNext ? "<w:keepNext/>" : "";
        if (spaceBeforePt is not null || spaceAfterPt is not null)
            sp += "<w:spacing" + (spaceBeforePt is { } b ? $" w:before=\"{(int)(b * 20)}\"" : "") + (spaceAfterPt is { } a ? $" w:after=\"{(int)(a * 20)}\"" : "") + "/>";
        Paragraph(runs, null, sp + (center ? "<w:jc w:val=\"center\"/>" : ""), htmlTag);
    }

    public void BulletRuns(IEnumerable<Run> runs) => Paragraph(runs, "ListBullet", htmlTag: "li");

    readonly List<int> _restartedLists = [];

    /// <summary>A numbering id for another numbered list that starts again at 1 (Builder.new_numbered_list).</summary>
    public int NewNumberedList()
    {
        int id = 3 + _restartedLists.Count;
        _restartedLists.Add(id);
        return id;
    }

    /// <summary>"1. Title. text" - a numbered paragraph (Builder.numbered); numId from NewNumberedList for a restarted list.</summary>
    public void Numbered(string title, string text, int? numId = null)
    {
        var runs = new List<Run> { new(title.TrimEnd('.') + ". ", Bold: true), new(text) };
        string pPr = (numId is { } id ? $"<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"{id}\"/></w:numPr>" : "") + "<w:spacing w:after=\"80\"/>";
        Paragraph(runs, "ListNumber", pPr, htmlTag: "li");
    }

    /// <summary>A table of run lists: every row given, first row styled by the caller through fill / runs.
    /// headerRow = the first row repeats on each page and is shown as th in the print view.</summary>
    public void TableRuns(IReadOnlyList<IReadOnlyList<List<Run>>> rows, IReadOnlyList<double> widthsIn, Func<int, int, string?> fill, bool headerRow = true)
    {
        CloseList();
        int n = widthsIn.Count;
        _body.Append("<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblBorders>");
        foreach (var e in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            _body.Append($"<w:{e} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"{LineColor}\"/>");
        _body.Append("</w:tblBorders><w:tblLayout w:type=\"fixed\"/><w:tblLook w:val=\"04A0\" w:firstRow=\"1\" w:lastRow=\"0\" w:firstColumn=\"1\" w:lastColumn=\"0\" w:noHBand=\"0\" w:noVBand=\"1\"/></w:tblPr><w:tblGrid>");
        foreach (var w in widthsIn) _body.Append($"<w:gridCol w:w=\"{Twips(w)}\"/>");
        _body.Append("</w:tblGrid>");
        _html.Append("<table>");
        for (int r = 0; r < rows.Count; r++)
        {
            bool head = headerRow && r == 0;
            _body.Append("<w:tr><w:trPr><w:cantSplit/>" + (head ? "<w:tblHeader/>" : "") + "</w:trPr>");
            _html.Append("<tr>");
            for (int c = 0; c < n; c++)
            {
                var runs = c < rows[r].Count ? rows[r][c] : [];
                string? shade = fill(r, c);
                _body.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{Twips(widthsIn[c])}\" w:type=\"dxa\"/>");
                if (shade is not null) _body.Append($"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{shade}\"/>");
                _body.Append("</w:tcPr><w:p><w:pPr><w:spacing w:after=\"20\"/></w:pPr>");
                foreach (var run in runs.Where(x => x.Text.Length > 0)) _body.Append(RunXml(run));
                _body.Append("</w:p></w:tc>");
                string tag = head ? "th" : "td", style = shade is not null ? $" style='background:#{shade}'" : "";
                string inner = string.Concat(runs.Select(RunHtml));
                _html.Append($"<{tag}{style}>{(inner.Length == 0 ? "&nbsp;" : inner)}</{tag}>");
            }
            _body.Append("</w:tr>");
            _html.Append("</tr>");
        }
        _body.Append("</w:tbl><w:p><w:pPr><w:spacing w:after=\"40\"/></w:pPr></w:p>");
        _html.Append("</table>");
    }

    public void H1(string t) => Paragraph([new Run(t)], "Heading1", htmlTag: "h1");
    public void H2(string t) => Paragraph([new Run(t)], "Heading2", htmlTag: "h2");

    public void Bullet(string text, string? boldLead = null)
    {
        var runs = new List<Run>();
        if (!string.IsNullOrEmpty(boldLead)) runs.Add(new Run(boldLead, Bold: true));
        runs.Add(new Run(text));
        Paragraph(runs, "ListBullet", htmlTag: "li");
    }

    /// <summary>A table like Builder.table: header row shaded, borders D5DBE1, rows never split across pages.
    /// fill(row, col) gives an extra cell shade (row counts body rows from 0), or null.</summary>
    public void Table(IReadOnlyList<string>? head, IEnumerable<IReadOnlyList<string?>> rows, IReadOnlyList<double> widthsIn,
                      bool firstColBold = false, Func<int, int, string?>? fill = null)
    {
        CloseList();
        int n = widthsIn.Count;
        var bodyRows = rows.ToList();
        _body.Append("<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblBorders>");
        foreach (var e in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            _body.Append($"<w:{e} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"{LineColor}\"/>");
        _body.Append("</w:tblBorders><w:tblLayout w:type=\"fixed\"/><w:tblCellMar><w:left w:w=\"108\" w:type=\"dxa\"/><w:right w:w=\"108\" w:type=\"dxa\"/></w:tblCellMar>")
             .Append("<w:tblLook w:val=\"04A0\" w:firstRow=\"1\" w:lastRow=\"0\" w:firstColumn=\"1\" w:lastColumn=\"0\" w:noHBand=\"0\" w:noVBand=\"1\"/></w:tblPr><w:tblGrid>");
        foreach (var w in widthsIn) _body.Append($"<w:gridCol w:w=\"{Twips(w)}\"/>");
        _body.Append("</w:tblGrid>");
        _html.Append("<table>");

        void Row(IReadOnlyList<string?> cells, bool header, int r)
        {
            _body.Append("<w:tr><w:trPr><w:cantSplit/>" + (header ? "<w:tblHeader/>" : "") + "</w:trPr>");
            _html.Append("<tr>");
            for (int i = 0; i < n; i++)
            {
                string text = i < cells.Count ? cells[i] ?? "" : "";
                bool bold = header || (firstColBold && i == 0);
                string? shade = header ? HeaderFill : fill?.Invoke(r, i) ?? (firstColBold && i == 0 ? FirstColFill : null);
                _body.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{Twips(widthsIn[i])}\" w:type=\"dxa\"/>");
                if (shade is not null) _body.Append($"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{shade}\"/>");
                _body.Append("</w:tcPr><w:p><w:pPr><w:keepNext/><w:spacing w:after=\"0\"/></w:pPr>")
                     .Append(RunXml(new Run(text, Bold: bold, Size: 9.5, Color: Graphite))).Append("</w:p></w:tc>");
                string tag = header ? "th" : "td";
                string style = shade is not null ? $" style='background:#{shade}'" : "";
                string inner = text.Length == 0 ? "&nbsp;" : H(text).Replace("\n", "<br>");
                if (bold && !header) inner = $"<b>{inner}</b>";
                _html.Append($"<{tag}{style}>{inner}</{tag}>");
            }
            _body.Append("</w:tr>");
            _html.Append("</tr>");
        }

        if (head is not null) Row(head.Cast<string?>().ToList(), true, -1);
        for (int r = 0; r < bodyRows.Count; r++) Row(bodyRows[r], false, r);
        _body.Append("</w:tbl>");
        _html.Append("</table>");
        _body.Append("<w:p><w:pPr><w:spacing w:after=\"40\"/></w:pPr></w:p>");
    }

    public void Kv(IEnumerable<IReadOnlyList<string?>> rows) => Table(null, rows, [1.8, 4.7], firstColBold: true);

    /// <summary>A native Word chart, centred, with an optional caption.</summary>
    public void Chart(ChartSpec chart, string? caption = null)
    {
        CloseList();
        _charts.Add(chart);
        int k = _charts.Count;
        long cx = (long)(chart.WidthIn * 914400), cy = (long)(chart.HeightIn * 914400);
        _body.Append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:r><w:drawing>")
             .Append($"<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>")
             .Append($"<wp:docPr id=\"{k}\" name=\"Chart {k}\"/><wp:cNvGraphicFramePr/>")
             .Append("<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">")
             .Append($"<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"rIdChart{k}\"/></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
        _html.Append("<div class='chart'>").Append(ChartSvg.Render(chart)).Append("</div>");
        if (caption is not null) P(caption, size: 9, color: Muted, italic: true);
    }

    public void Footer(string text) => _footer = text;

    // ------------------------------------------------------------------ package
    public byte[] ToBytes()
    {
        CloseList();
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
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
                "<Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/>" +
                "<Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>" +
                "<Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/>" +
                "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>" +
                "<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/>");
            for (int i = 1; i <= _charts.Count; i++)
                ct.Append($"<Override PartName=\"/word/charts/chart{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.chart+xml\"/>");
            ct.Append("</Types>");
            Add("[Content_Types].xml", ct.ToString());
            Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
                "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/></Relationships>");
            var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            Add("docProps/core.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                $"<dc:creator>Titanium Analytics</dc:creator><dcterms:created xsi:type=\"dcterms:W3CDTF\">{now}</dcterms:created><dcterms:modified xsi:type=\"dcterms:W3CDTF\">{now}</dcterms:modified></cp:coreProperties>");
            Add("docProps/app.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>Titanium Analytics</Application></Properties>");
            var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                "<Relationship Id=\"rIdNumbering\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>" +
                "<Relationship Id=\"rIdSettings\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings\" Target=\"settings.xml\"/>" +
                "<Relationship Id=\"rIdFooter1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/>");
            for (int i = 1; i <= _charts.Count; i++)
                rels.Append($"<Relationship Id=\"rIdChart{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart\" Target=\"charts/chart{i}.xml\"/>");
            Add("word/_rels/document.xml.rels", rels.Append("</Relationships>").ToString());
            Add("word/document.xml", DocumentXml());
            Add("word/styles.xml", StylesXml);
            Add("word/numbering.xml", NumberingXml.Replace("</w:numbering>", string.Concat(_restartedLists.Select(id =>
                $"<w:num w:numId=\"{id}\"><w:abstractNumId w:val=\"1\"/><w:lvlOverride w:ilvl=\"0\"><w:startOverride w:val=\"1\"/></w:lvlOverride></w:num>")) + "</w:numbering>"));
            Add("word/settings.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:settings xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:defaultTabStop w:val=\"720\"/><w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat></w:settings>");
            Add("word/footer1.xml", FooterXml());
            for (int i = 0; i < _charts.Count; i++) Add($"word/charts/chart{i + 1}.xml", _charts[i].ToXml());
        }
        return ms.ToArray();
    }

    /// <summary>The printable HTML page of this report (Print button).</summary>
    public string ToHtml(string title)
    {
        CloseList();
        return PrintPage.Wrap(title, _html.ToString());
    }

    string DocumentXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"><w:body>" + _body +
        "<w:sectPr>" + (_footer.Length > 0 ? "<w:footerReference w:type=\"default\" r:id=\"rIdFooter1\"/>" : "") + "<w:pgSz w:w=\"12240\" w:h=\"15840\"/>" +
        $"<w:pgMar w:top=\"{Twips(_marginTB)}\" w:right=\"{Twips(_marginLR)}\" w:bottom=\"{Twips(_marginTB)}\" w:left=\"{Twips(_marginLR)}\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";

    string FooterXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:ftr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:pPr><w:pStyle w:val=\"Footer\"/></w:pPr>" +
        RunXml(new Run(_footer + "    Page ", Size: 8, Color: Muted)) +
        $"<w:r><w:rPr><w:color w:val=\"{Muted}\"/><w:sz w:val=\"16\"/></w:rPr><w:fldChar w:fldCharType=\"begin\"/></w:r>" +
        $"<w:r><w:rPr><w:color w:val=\"{Muted}\"/><w:sz w:val=\"16\"/></w:rPr><w:instrText xml:space=\"preserve\"> PAGE </w:instrText></w:r>" +
        $"<w:r><w:rPr><w:color w:val=\"{Muted}\"/><w:sz w:val=\"16\"/></w:rPr><w:fldChar w:fldCharType=\"separate\"/></w:r>" +
        $"<w:r><w:rPr><w:color w:val=\"{Muted}\"/><w:sz w:val=\"16\"/></w:rPr><w:t>1</w:t></w:r>" +
        $"<w:r><w:rPr><w:color w:val=\"{Muted}\"/><w:sz w:val=\"16\"/></w:rPr><w:fldChar w:fldCharType=\"end\"/></w:r></w:p></w:ftr>";

    const string StylesXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
        "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"Calibri\" w:cs=\"Calibri\"/><w:sz w:val=\"21\"/><w:szCs w:val=\"21\"/><w:lang w:val=\"en-US\"/></w:rPr></w:rPrDefault>" +
        "<w:pPrDefault><w:pPr><w:spacing w:after=\"120\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
        "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/>" +
        "<w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before=\"280\" w:after=\"120\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val=\"1F2A33\"/><w:sz w:val=\"30\"/><w:szCs w:val=\"30\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/>" +
        "<w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before=\"200\" w:after=\"120\"/><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val=\"1F2A33\"/><w:sz w:val=\"24\"/><w:szCs w:val=\"24\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"ListBullet\"><w:name w:val=\"List Bullet\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr><w:spacing w:after=\"60\"/><w:ind w:left=\"360\" w:hanging=\"360\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"ListNumber\"><w:name w:val=\"List Number\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"2\"/></w:numPr><w:spacing w:after=\"80\"/><w:ind w:left=\"360\" w:hanging=\"360\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Footer\"><w:name w:val=\"footer\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:spacing w:after=\"0\"/></w:pPr></w:style>" +
        "<w:style w:type=\"table\" w:default=\"1\" w:styleId=\"TableNormal\"><w:name w:val=\"Normal Table\"/><w:tblPr><w:tblInd w:w=\"0\" w:type=\"dxa\"/><w:tblCellMar><w:top w:w=\"0\" w:type=\"dxa\"/><w:left w:w=\"108\" w:type=\"dxa\"/><w:bottom w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"108\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>" +
        "</w:styles>";

    const string NumberingXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:numbering xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
        "<w:abstractNum w:abstractNumId=\"0\"><w:multiLevelType w:val=\"singleLevel\"/><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"•\"/><w:lvlJc w:val=\"left\"/>" +
        "<w:pPr><w:ind w:left=\"360\" w:hanging=\"360\"/></w:pPr><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\"/></w:rPr></w:lvl></w:abstractNum>" +
        "<w:abstractNum w:abstractNumId=\"1\"><w:multiLevelType w:val=\"singleLevel\"/><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/><w:lvlJc w:val=\"left\"/>" +
        "<w:pPr><w:ind w:left=\"360\" w:hanging=\"360\"/></w:pPr></w:lvl></w:abstractNum>" +
        "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num><w:num w:numId=\"2\"><w:abstractNumId w:val=\"1\"/></w:num></w:numbering>";
}
