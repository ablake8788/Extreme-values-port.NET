using System.Globalization;
using System.Net;
using System.Text;

namespace TitaniumAnalytics.Reports.Ooxml;

/// <summary>Draws a ChartSpec as inline SVG for the printable HTML view (the .docx/.xlsx carry the native chart).</summary>
public static class ChartSvg
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(double v) => v.ToString("0.#", Inv);
    static string H(string s) => WebUtility.HtmlEncode(s);

    /// <summary>standalone = a file / image of its own (fixed pixel size, scaled by scale); else it fits the page width.</summary>
    public static string Render(ChartSpec c, bool standalone = false, double scale = 1.6)
    {
        double W = c.WidthIn * 110, Hh = c.HeightIn * 110;
        bool horiz = c.Kind == ChartKind.BarHorizontal;
        var legend = c.Legend ? c.Series.Where(s => s.InLegend).ToList() : [];
        if (legend.Count < 2) legend = [];
        // legend items in rows that fit the width
        var rowsL = new List<List<(ChartSeries S, double X)>>();
        {
            double x = 0; var row = new List<(ChartSeries, double)>();
            foreach (var s in legend)
            {
                double w = 22 + 4.6 * s.Name.Length;
                if (x + w > W - 20 && row.Count > 0) { rowsL.Add(row); row = []; x = 0; }
                row.Add((s, x)); x += w;
            }
            if (row.Count > 0) rowsL.Add(row);
        }
        double top = (c.Title.Length > 0 ? 22 : 8) + 13 * rowsL.Count + (rowsL.Count > 0 ? 4 : 0);
        double left = horiz ? 10 + 6.2 * Math.Min(28, c.Categories.Select(x => x.Length).DefaultIfEmpty(4).Max()) : 52;
        double right = c.Series.Any(s => s.SecondaryAxis) ? 48 : 16;
        double bottom = c.Kind == ChartKind.TimeScatter || horiz ? 26 : 46;
        double pw = W - left - right, ph = Hh - top - bottom;
        var size = standalone ? $"width='{F(W * scale)}' height='{F(Hh * scale)}'" : $"width='100%' style='max-width:{F(W)}px'";
        var sb = new StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {F(W)} {F(Hh)}' {size} font-family='Calibri,Arial,sans-serif' font-size='9px'>");
        sb.Append($"<rect width='{F(W)}' height='{F(Hh)}' fill='#fff'/>");
        if (c.Title.Length > 0) sb.Append($"<text x='{F(W / 2)}' y='14' text-anchor='middle' font-weight='bold' font-size='11' fill='#1f2a33'>{H(c.Title)}</text>");
        for (int r = 0; r < rowsL.Count; r++)
        {
            double rowW = rowsL[r].Sum(it => 22 + 4.6 * it.S.Name.Length), x0 = (W - rowW) / 2, y = (c.Title.Length > 0 ? 22 : 8) + 13 * r + 8;
            foreach (var (s, x) in rowsL[r])
            {
                sb.Append(s.Markers
                    ? $"<circle cx='{F(x0 + x + 5)}' cy='{F(y - 3)}' r='3' fill='#{s.Color}'/>"
                    : $"<rect x='{F(x0 + x)}' y='{F(y - 4)}' width='12' height='2.5' fill='#{s.Color}'/>");
                sb.Append($"<text x='{F(x0 + x + 15)}' y='{F(y)}' fill='#333' font-size='8'>{H(s.Name)}</text>");
            }
        }

        static (double Lo, double Hi, double Step) Nice(double lo, double hi, bool zero)
        {
            if (zero) { lo = Math.Min(0, lo); hi = Math.Max(0, hi); }
            if (!(hi > lo)) { hi = lo + 1; }
            double raw = (hi - lo) / 5, mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double step = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * mag).First(s => s >= raw);
            return (Math.Floor(lo / step) * step, Math.Ceiling(hi / step) * step, step);
        }

        IEnumerable<double> Vals(IEnumerable<ChartSeries> ss) => ss.SelectMany(s => s.Values).Where(v => v is { } x && double.IsFinite(x)).Select(v => v!.Value);

        if (c.Kind == ChartKind.TimeScatter)
        {
            var all = c.Series.Where(s => s.X is { Count: > 0 }).ToList();
            if (all.Count == 0) return sb.Append("</svg>").ToString();
            double x0 = all.Min(s => s.X!.Min()), x1 = all.Max(s => s.X!.Max());
            if (!(x1 > x0)) x1 = x0 + 1;
            var prim = c.Series.Where(s => !s.SecondaryAxis).ToList();
            var sec = c.Series.Where(s => s.SecondaryAxis).ToList();
            var (y0, y1, ys) = Nice(Vals(prim).DefaultIfEmpty(0).Min(), Vals(prim).DefaultIfEmpty(1).Max(), false);
            Axes(sb, left, top, pw, ph, y0, y1, ys, c.ValueAxisTitle);
            if (sec.Count > 0 && Vals(sec).Any())
            {
                var (s0, s1, ss) = Nice(Vals(sec).Min(), Vals(sec).Max(), false);
                for (double v = s0; v <= s1 + ss / 2; v += ss)
                    sb.Append($"<text x='{F(left + pw + 4)}' y='{F(top + ph - (v - s0) / (s1 - s0) * ph + 3)}' fill='#ff1a1a'>{H(Tick(v))}</text>");
                foreach (var s in sec) Path(sb, s, t => left + (t - x0) / (x1 - x0) * pw, v => top + ph - (v - s0) / (s1 - s0) * ph);
            }
            foreach (var s in prim) Path(sb, s, t => left + (t - x0) / (x1 - x0) * pw, v => top + ph - (v - y0) / (y1 - y0) * ph);
            for (int i = 0; i <= 5; i++)
            {
                double t = x0 + (x1 - x0) * i / 5;
                sb.Append($"<text x='{F(left + pw * i / 5)}' y='{F(top + ph + 14)}' text-anchor='middle' fill='#555'>{H(c.XIsDate ? DateTime.FromOADate(t).ToString((x1 - x0) > 3 ? "MMM d" : "MMM d HH:mm", Inv) : Tick(t))}</text>");
            }
            return sb.Append("</svg>").ToString();
        }

        int n = c.Categories.Count;
        if (n == 0) return sb.Append("</svg>").ToString();
        bool bars = c.Kind != ChartKind.Line;
        double top0 = c.Stacked ? Enumerable.Range(0, n).Select(i => c.Series.Sum(p => p.Values[i] is { } pv && double.IsFinite(pv) ? pv : 0)).DefaultIfEmpty(1).Max()
                                : Vals(c.Series).DefaultIfEmpty(1).Max();
        var (a0, a1, astep) = Nice(Vals(c.Series).DefaultIfEmpty(0).Min(), top0 * (c.DataLabels ? 1.15 : 1), bars);
        if (horiz)
        {
            double band = ph / n, bh = band * 0.62 / c.Series.Count;
            for (double v = a0; v <= a1 + astep / 2; v += astep)
            {
                double x = left + (v - a0) / (a1 - a0) * pw;
                sb.Append($"<line x1='{F(x)}' x2='{F(x)}' y1='{F(top)}' y2='{F(top + ph)}' stroke='#e6e6e6'/><text x='{F(x)}' y='{F(top + ph + 12)}' text-anchor='middle' fill='#555'>{H(Tick(v))}</text>");
            }
            if (c.ValueAxisTitle is { Length: > 0 } vt) sb.Append($"<text x='{F(left + pw / 2)}' y='{F(Hh - 2)}' text-anchor='middle' fill='#555'>{H(vt)}</text>");
            for (int i = 0; i < n; i++)
            {
                sb.Append($"<text x='{F(left - 4)}' y='{F(top + band * i + band / 2 + 3)}' text-anchor='end' fill='#333'>{H(c.Categories[i])}</text>");
                for (int k = 0; k < c.Series.Count; k++)
                {
                    var s = c.Series[k];
                    if (s.Values[i] is not { } v || !double.IsFinite(v)) continue;
                    double y = top + band * i + band * 0.19 + bh * k, x = left + (0 - a0) / (a1 - a0) * pw, w = v / (a1 - a0) * pw;
                    string col = s.PointColors is { } pc && i < pc.Count ? pc[i] : s.Color;
                    sb.Append($"<rect x='{F(Math.Min(x, x + w))}' y='{F(y)}' width='{F(Math.Abs(w))}' height='{F(bh)}' fill='#{col}'/>");
                    if (c.DataLabels) sb.Append($"<text x='{F(x + w + 3)}' y='{F(y + bh / 2 + 3)}' fill='#333'>{H(v.ToString(NetFmt(c.DataLabelFormat), Inv))}</text>");
                }
            }
            return sb.Append("</svg>").ToString();
        }
        Axes(sb, left, top, pw, ph, a0, a1, astep, c.ValueAxisTitle);
        double bandW = pw / n;
        double Y(double v) => top + ph - (v - a0) / (a1 - a0) * ph;
        int every = Math.Max(1, (int)Math.Ceiling(n / 18.0));
        for (int i = 0; i < n; i += every)
            sb.Append($"<text transform='translate({F(left + bandW * i + bandW / 2)},{F(top + ph + 8)}) rotate(-40)' text-anchor='end' fill='#555' font-size='8'>{H(c.Categories[i])}</text>");
        for (int k = 0; k < c.Series.Count; k++)
        {
            var s = c.Series[k];
            if (bars && c.Stacked)
            {
                double bw = bandW * 0.62;
                for (int i = 0; i < n; i++)
                {
                    if (s.Values[i] is not { } v || !double.IsFinite(v) || v == 0) continue;
                    double below = c.Series.Take(k).Sum(p => p.Values[i] is { } pv && double.IsFinite(pv) ? pv : 0);
                    double x = left + bandW * i + bandW * 0.19;
                    sb.Append($"<rect x='{F(x)}' y='{F(Y(below + v))}' width='{F(bw)}' height='{F(Math.Abs(Y(below) - Y(below + v)))}' fill='#{s.Color}'/>");
                }
            }
            else if (bars)
            {
                double bw = bandW * 0.62 / c.Series.Count;
                for (int i = 0; i < n; i++)
                {
                    if (s.Values[i] is not { } v || !double.IsFinite(v)) continue;
                    double x = left + bandW * i + bandW * 0.19 + bw * k;
                    string col = s.PointColors is { } pc && i < pc.Count ? pc[i] : s.Color;
                    sb.Append($"<rect x='{F(x)}' y='{F(Math.Min(Y(v), Y(0)))}' width='{F(bw)}' height='{F(Math.Abs(Y(0) - Y(v)))}' fill='#{col}'/>");
                    if (c.DataLabels) sb.Append($"<text x='{F(x + bw / 2)}' y='{F(Y(v) - 3)}' text-anchor='middle' fill='#333'>{H(v.ToString(NetFmt(c.DataLabelFormat), Inv))}</text>");
                }
            }
            else
            {
                var d = new StringBuilder(); bool pen = false;
                for (int i = 0; i < n; i++)
                {
                    if (s.Values[i] is not { } v || !double.IsFinite(v)) { pen = false; continue; }
                    d.Append(pen ? " L" : " M").Append(F(left + bandW * i + bandW / 2)).Append(',').Append(F(Y(v)));
                    pen = true;
                    if (s.Markers) sb.Append($"<circle cx='{F(left + bandW * i + bandW / 2)}' cy='{F(Y(v))}' r='2.2' fill='#{s.Color}'/>");
                }
                sb.Append($"<path d='{d}' fill='none' stroke='#{s.Color}' stroke-width='{F(s.LineWidthPt * 1.2)}'{(s.Dashed ? " stroke-dasharray='4 3'" : "")}/>");
            }
        }
        return sb.Append("</svg>").ToString();
    }

    static string NetFmt(string excel) => excel.Replace("\"", "");

    static string Tick(double v) => Math.Abs(v) >= 1000 ? v.ToString("#,0", Inv) : v.ToString("0.##", Inv);

    static void Axes(StringBuilder sb, double left, double top, double pw, double ph, double y0, double y1, double step, string? title)
    {
        for (double v = y0; v <= y1 + step / 2; v += step)
        {
            double y = top + ph - (v - y0) / (y1 - y0) * ph;
            sb.Append($"<line x1='{F(left)}' x2='{F(left + pw)}' y1='{F(y)}' y2='{F(y)}' stroke='#e6e6e6'/><text x='{F(left - 4)}' y='{F(y + 3)}' text-anchor='end' fill='#555'>{H(Tick(v))}</text>");
        }
        sb.Append($"<line x1='{F(left)}' x2='{F(left + pw)}' y1='{F(top + ph)}' y2='{F(top + ph)}' stroke='#999'/>");
        if (title is { Length: > 0 }) sb.Append($"<text transform='translate(10,{F(top + ph / 2)}) rotate(-90)' text-anchor='middle' fill='#555'>{H(title)}</text>");
    }

    static void Path(StringBuilder sb, ChartSeries s, Func<double, double> X, Func<double, double> Y)
    {
        var xs = s.X!;
        if (s.Markers)
        {
            // one dot per screen spot is enough: dots that would land on the same half-pixel are drawn once
            var seen = new HashSet<(int, int)>();
            var dots = new StringBuilder();
            for (int i = 0; i < xs.Count; i++)
                if (s.Values[i] is { } v && double.IsFinite(v) && seen.Add(((int)(X(xs[i]) * 2), (int)(Y(v) * 2))))
                    dots.Append($"M{F(X(xs[i]))} {F(Y(v))}h0");
            if (dots.Length > 0) sb.Append($"<path d='{dots}' stroke='#{s.Color}' stroke-width='3.4' stroke-linecap='round' fill='none'/>");
            return;
        }
        // thin the line to about 1500 points so the page stays light
        int every = Math.Max(1, xs.Count / 1500);
        var d = new StringBuilder(); bool pen = false;
        for (int i = 0; i < xs.Count; i += every)
        {
            if (s.Values[i] is not { } v || !double.IsFinite(v)) { pen = false; continue; }
            d.Append(pen ? " L" : " M").Append(F(X(xs[i]))).Append(',').Append(F(Y(v)));
            pen = true;
        }
        sb.Append($"<path d='{d}' fill='none' stroke='#{s.Color}' stroke-width='{F(Math.Max(0.6, s.LineWidthPt * 0.8))}'{(s.Dashed ? " stroke-dasharray='4 3'" : "")}/>");
    }
}

/// <summary>The printable page around a report's HTML (same look as print_view.py; the print dialog opens by itself).</summary>
public static class PrintPage
{
    const string Css = """
body { font-family: Arial, Helvetica, sans-serif; font-size: 10.5pt; color: #1f2a33; margin: 24px auto; max-width: 960px; }
h1 { font-size: 15pt; color: #1F3B63; margin: 18px 0 6px; } h2 { font-size: 12.5pt; margin: 14px 0 4px; } h3 { font-size: 11pt; margin: 10px 0 4px; }
.title { font-size: 20pt; font-weight: bold; margin: 0 0 4px; } .sub { color: #5d6975; font-size: 12pt; }
.info { color: #5d6975; font-size: 10pt; border-bottom: 2px solid #2f6fed; padding-bottom: 6px; }
p { margin: 0 0 6px; line-height: 1.4; } ul, ol { margin: 0 0 6px 22px; padding: 0; } li { margin: 2px 0; }
table { border-collapse: collapse; margin: 6px 0 10px; width: 100%; page-break-inside: auto; }
td, th { border: 1px solid #c9d0d8; padding: 3px 6px; vertical-align: top; font-size: 9.5pt; text-align: left; }
th { background: #EDF0F3; }
tr { page-break-inside: avoid; }
.chart { margin: 8px auto; text-align: center; page-break-inside: avoid; }
.sheet { page-break-before: always; } .sheet:first-of-type { page-break-before: auto; }
.sheet-name { font-size: 14pt; font-weight: bold; color: #1F3B63; border-bottom: 2px solid #7BAAF7; margin: 0 0 8px; padding-bottom: 2px; }
.note { color: #5d6975; font-style: italic; font-size: 9pt; }
.bar { position: sticky; top: 0; background: #f3f7ff; border: 1px solid #c9d8f6; padding: 8px 12px; border-radius: 6px; margin-bottom: 14px;
       display: flex; gap: 10px; align-items: center; font-size: 10pt; }
.bar button { font: inherit; padding: 4px 12px; cursor: pointer; }
@media print { .bar { display: none; } body { margin: 0; max-width: none; } }
""";

    public static string Wrap(string title, string body)
    {
        var t = WebUtility.HtmlEncode(title);
        return $"<!DOCTYPE html><html><head><meta charset='utf-8'><title>{t}</title><style>{Css}</style></head><body>" +
               $"<div class='bar'><b>{t}</b><span style='margin-left:auto'></span>" +
               "<button onclick='window.print()'>Print</button><button onclick='window.close()'>Close</button></div>" +
               body + "<script>window.addEventListener('load',function(){setTimeout(function(){window.print();},500);});</script></body></html>";
    }
}
