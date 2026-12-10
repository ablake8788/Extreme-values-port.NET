using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Reports.Ooxml;

namespace TitaniumAnalytics.Reports;

/// <summary>
/// The "Generated report" (statistical, no AI): report_generator.generate_markdown_report and
/// stat_report_files.build_docx / build_xlsx of the Python app.
/// </summary>
public static partial class StatReport
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string N0(long v) => v.ToString("N0", Inv);

    // ------------------------------------------------------------------ outside temperature
    public sealed record OutsideGap(string Label, int Readings, double MeanGap, double MaxGap, string MaxTime, double MinGap, string MinTime,
                                    double OutsideWarmerPct, double OutsideMean, double ValueMean, double? Correlation, string Unit);

    static string UnitText(string label)
    {
        string u = label.Contains('[') ? label[(label.LastIndexOf('[') + 1)..].TrimEnd(']').Trim() : "";
        return u.ToLowerInvariant() switch { "fahrenheit" => "°F", "celsius" => "°C", _ => u };
    }

    /// <summary>outside_gap_stats: outside temperature − value for each site / sensor.</summary>
    public static List<OutsideGap> OutsideGapStats(AnalysisTable t, string valueLabel)
    {
        var outList = new List<OutsideGap>();
        if (ReportCharts.ReferenceSeries(t, valueLabel) is null) return outList;
        var o = t.Reference!.Values.Select(x => x is { } d && double.IsFinite(d) ? d : double.NaN).ToArray();   // measured only
        var blocks = ReportCharts.SeriesBlocks(t);
        if (blocks.Count == 0) blocks = [(0, t.Count, valueLabel.Length > 0 ? valueLabel : "Value", "")];
        var names = ReportCharts.ShortSeriesNames(blocks.Select(b => b.Label).ToList());
        for (int k = 0; k < blocks.Count; k++)
        {
            var (a, b, _, _) = blocks[k];
            var idx = Enumerable.Range(a, b - a).Where(i => double.IsFinite(o[i]) && double.IsFinite(t.Value[i])).ToList();
            if (idx.Count < 2) continue;
            var g = idx.Select(i => o[i] - t.Value[i]).ToArray();
            int iMax = 0, iMin = 0;
            for (int i = 1; i < g.Length; i++) { if (g[i] > g[iMax]) iMax = i; if (g[i] < g[iMin]) iMin = i; }
            var ob = idx.Select(i => o[i]).ToArray();
            var vb = idx.Select(i => t.Value[i]).ToArray();
            double? corr = null;
            if (idx.Count >= 24 && Py.Std(ob, 0) > 0 && Py.Std(vb, 0) > 0) corr = Py.RoundPy(Corr(ob, vb), 2);
            string Tm(int j) { var s = t.Timestamp.Text(idx[j]) ?? "NaT"; return s.Length > 16 ? s[..16] : s; }
            outList.Add(new OutsideGap(names[k], idx.Count, Py.RoundPy(Py.Mean(g), 2), Py.RoundPy(g[iMax], 2), Tm(iMax), Py.RoundPy(g[iMin], 2), Tm(iMin),
                                       Py.RoundPy(100 * (g.Count(x => x > 0) / (double)g.Length), 1), Py.RoundPy(Py.Mean(ob), 2), Py.RoundPy(Py.Mean(vb), 2), corr, UnitText(valueLabel)));
        }
        return outList;
    }

    static double Corr(double[] a, double[] b)
    {
        double ma = Py.Mean(a), mb = Py.Mean(b), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { double x = a[i] - ma, y = b[i] - mb; sab += x * y; saa += x * x; sbb += y * y; }
        return sab / Math.Sqrt(saa * sbb);
    }

    // ------------------------------------------------------------------ findings and recommendations
    /// <summary>_fmt_ts: the time without " 00:00:00" for daily data.</summary>
    static string FmtTs(string? s) => s is null ? "?" : s.EndsWith(" 00:00:00") ? s[..^9] : s;

    static (int Len, string? Start, string? End) LongestRun(AnalysisTable t, HashSet<string> states)
    {
        int best = 0, bestStart = -1, run = 0;
        for (int i = 0; i < t.Count; i++)
        {
            if (states.Contains(t.State[i])) { run++; if (run > best) { best = run; bestStart = i - run + 1; } }
            else run = 0;
        }
        return best == 0 ? (0, null, null) : (best, t.Timestamp.Text(bestStart), t.Timestamp.Text(bestStart + best - 1));
    }

    /// <summary>f"{x:g}"</summary>
    static string G(double x) => Py.FormatG(x);
    /// <summary>str(float)</summary>
    static string S(double x) => Py.FloatRepr(x);

    static string MaxGapFinding(ExtremeParams ext, AnalysisSummary s)
    {
        double gap = ext.MaxGapMinutes;
        if (gap <= 0) return "Max time gap is off: every reading in the file was used in the calculations.";
        string note = s.MaxGapNote ?? "";
        if (note.Length > 0)
            return note.Replace("Max time gap not applied:", $"Max time gap ({G(gap)} min) was not applied:") + " Every reading in the file was used.";
        int removed = s.SkippedReadings, used = s.RowCount;
        int total = s.ReadingsInFile != 0 ? s.ReadingsInFile : used + removed;
        if (removed == 0)
            return $"Max time gap ({G(gap)} min): no reading came more than {G(gap)} min after the previous one, so all {N0(total)} readings were used.";
        double pct = total != 0 ? removed / (double)total * 100 : 0;
        return $"Max time gap ({G(gap)} min): {N0(removed)} reading(s) ({pct.ToString("F2", Inv)}%) came more than {G(gap)} min after " +
               $"the previous reading and were removed from all calculations and results; the analysis used {N0(used)} of {N0(total)} readings.";
    }

    public static List<string> Findings(AnalysisTable t, AnalysisSummary s, ExtremeParams ext, ChangeParams chg)
    {
        var f = new List<string>();
        int n = s.RowCount;
        f.Add(MaxGapFinding(ext, s));
        double extPct = n != 0 ? s.ExtremePeriods / (double)n * 100 : 0;
        if (s.MaxAbsZScore is { } z && !double.IsNaN(z))
            f.Add($"{s.ExtremePeriods} of {n} periods ({Pct1(extPct)}%) were flagged Extreme under the {s.BaselineMethod} method; peak |Z| observed was {z.ToString("F2", Inv)}.");
        else
            f.Add($"{s.ExtremePeriods} of {n} periods ({Pct1(extPct)}%) were flagged Extreme. A peak Z-score could not be computed — the data may be constant or too short for " +
                  "the chosen window (no variability within the baseline).");
        var (len, p0, p1) = LongestRun(t, ["Persistent", "Confirmed/Materialized Shift"]);
        if (len > 0) f.Add($"The longest sustained deviation lasted {len} consecutive periods ({FmtTs(p0)} to {FmtTs(p1)}).");
        if (s.ConfirmedShiftPeriods > 0)
            f.Add($"{s.ConfirmedShiftPeriods} period(s) reached Confirmed/Materialized Shift status — a sustained deviation of at least N_M={ext.NM} periods with mean |Z| ≥ K_M={S(ext.KM)}.");
        else if (s.PersistentPeriods > 0)
            f.Add($"No period reached Confirmed/Materialized Shift status, though {s.PersistentPeriods} period(s) reached Persistent (≥ N_P={ext.NP} periods). The longest run ({len} periods) fell short of N_M={ext.NM}.");
        else
            f.Add("No sustained deviations were detected — any Extreme periods present were isolated, single-period events.");
        if (s.AbnormalChangePeriods > 0)
            f.Add($"{s.AbnormalChangePeriods} abnormal rate-of-change period(s) detected; {s.MaterialChangePeriods} of those recurred often enough within the " +
                  $"trailing {chg.FrequencyWindow}-period window to be classified Material Change.");
        else
            f.Add("No abnormal rate-of-change periods were detected.");
        if (s.MaterialExtremePeriods > 0)
        {
            int top = -1;
            for (int i = 0; i < t.Count; i++)
                if (!double.IsNaN(t.MaterialityScore[i]) && (top < 0 || t.MaterialityScore[i] > t.MaterialityScore[top])) top = i;
            if (top >= 0)
                f.Add($"{s.MaterialExtremePeriods} period(s) were flagged Material Extreme (magnitude and duration criteria both met); the highest MaterialityScore was " +
                      $"{t.MaterialityScore[top].ToString("F2", Inv)} at {FmtTs(t.Timestamp.Text(top))}.");
        }
        else f.Add("No periods met both the magnitude and duration criteria for Material Extreme status.");
        return f;
    }

    static string Pct1(double v) => Core.Trends.Stats.Fixed(v, 1, false);

    public static List<string> Recommendations(AnalysisSummary s)
    {
        var r = new List<string>();
        int n = Math.Max(s.RowCount, 1);
        double extPct = s.ExtremePeriods / (double)n * 100;
        if (s.ConfirmedShiftPeriods == 0 && s.PersistentPeriods > 0)
            r.Add("No period reached Confirmed/Materialized Shift under the current settings, but sustained deviations were present. Consider widening `Window` and/or lowering `N_M` " +
                  "or `K_M`, then re-run to see whether the persistence resolves before or after confirmation — a wider window will make the baseline lag longer, keeping Z elevated " +
                  "further into any sustained event.");
        if (extPct > 15)
            r.Add($"{Pct1(extPct)}% of periods were flagged Extreme, which is a high proportion. Consider raising `K_E` or widening `Window` — the current thresholds may be " +
                  "flagging normal variability rather than genuine anomalies.");
        else if (extPct == 0)
            r.Add("No periods were flagged Extreme at all. If deviations were expected in this data, consider lowering `K_E` or narrowing `Window` so the baseline responds faster to local changes.");
        if (s.AbnormalChangePeriods > 0 && s.MaterialChangePeriods == 0)
            r.Add("Abnormal rate-of-change periods were detected but none recurred often enough to be classified Material Change. If isolated large jumps should still be actionable, " +
                  "consider lowering `frequency_min_count`.");
        r.Add("Run this same dataset at two or more `Window` settings before trusting a single configuration's Confirmed/Materialized Shift count — this framework is sensitive to " +
              "window width by design, and a single run can under- or over-report materiality.");
        r.Add("Treat an unexpected Confirmed/Materialized Shift as a prompt to inspect the underlying data rather than assuming the flag is a false positive — a wider window can surface real, " +
              "if unplanned, sustained structure in the data.");
        return r;
    }

    static string MaxGapText(ExtremeParams ext, AnalysisSummary s)
    {
        double gap = ext.MaxGapMinutes;
        if (gap <= 0) return "off - all readings used";
        string note = s.MaxGapNote ?? "";
        if (note.Length > 0) return $"{G(gap)} min - " + note.Replace("Max time gap not applied: ", "not applied: ");
        int n = s.SkippedReadings;
        return n != 0 ? $"{G(gap)} min - {N0(n)} reading(s) after a longer gap removed from all calculations" : $"{G(gap)} min - no gap was longer, all readings used";
    }

    /// <summary>The summary as Python prints its dict (key order of the engine, Python str() of each value).</summary>
    static IEnumerable<(string Key, string Value)> SummaryRows(AnalysisSummary s)
    {
        yield return ("row_count", s.RowCount.ToString(Inv));
        yield return ("readings_in_file", s.ReadingsInFile.ToString(Inv));
        yield return ("baseline_method", s.BaselineMethod);
        yield return ("extreme_periods", s.ExtremePeriods.ToString(Inv));
        yield return ("persistent_periods", s.PersistentPeriods.ToString(Inv));
        yield return ("confirmed_shift_periods", s.ConfirmedShiftPeriods.ToString(Inv));
        yield return ("material_extreme_periods", s.MaterialExtremePeriods.ToString(Inv));
        yield return ("abnormal_change_periods", s.AbnormalChangePeriods.ToString(Inv));
        yield return ("material_change_periods", s.MaterialChangePeriods.ToString(Inv));
        yield return ("max_gap_minutes", S(s.MaxGapMinutes));
        yield return ("skipped_readings", s.SkippedReadings.ToString(Inv));
        yield return ("max_abs_zscore", s.MaxAbsZScore is { } z ? S(z) : s.RowCount > 0 ? "nan" : "None");
        static string Line(string group, string? sid, int rows, int ext) =>
            string.Join(" · ", new[] { group, string.IsNullOrEmpty(sid) ? null : $"SensorID {sid}" }.Where(x => !string.IsNullOrEmpty(x))) +
            $" ({N0(rows)} readings, {N0(ext)} extreme)";
        if (s.Groups is { Count: > 0 } g) yield return ("groups", string.Join("<br>", g.Select(x => Line(x.Group, x.SensorId, x.RowCount, x.ExtremePeriods))));
        else if (s.Groups is { Count: 0 }) yield return ("groups", "[]");
        if (s.Series is { Count: > 0 } se) yield return ("series", string.Join("<br>", se.Select(x => Line(x.Group, x.SensorId, x.RowCount, x.ExtremePeriods))));
        else if (s.Series is { Count: 0 }) yield return ("series", "[]");
    }

    static string Title(string key) => string.Join(' ', key.Split('_').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));

    /// <summary>generate_markdown_report</summary>
    public static string Markdown(AnalysisTable t, AnalysisSummary s, ExtremeParams ext, ChangeParams chg, string valueColumn, string sourceFilename = "", DateTime? now = null)
    {
        var findings = Findings(t, s, ext, chg);
        var recs = Recommendations(s);
        var L = new List<string> { $"# Results Analysis: {valueColumn}" };
        if (sourceFilename.Length > 0) L.Add($"### Source: `{sourceFilename}`");
        L.Add($"*Generated {(now ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", Inv)} by Extreme & Change Analytics Lab*");
        L.AddRange(["", "---", "", "## 1. Configuration", "", "| Parameter | Value |", "|---|---|"]);
        L.Add($"| Baseline method | {ext.BaselineMethod} |");
        L.Add($"| Window (W) | {ext.Window} |");
        L.Add($"| K_E / K_P | {S(ext.KE)} / {S(ext.KP)} |");
        L.Add($"| N_P / N_M | {ext.NP} / {ext.NM} |");
        L.Add($"| K_M | {S(ext.KM)} |");
        L.Add($"| ROC window / baseline window | {chg.RocWindow} / {chg.RocBaselineWindow} |");
        L.Add($"| ROC_K | {S(chg.RocK)} |");
        L.Add($"| Max time gap | {MaxGapText(ext, s)} |");
        L.AddRange(["", "![Time series with detection overlay](chart.png)", "", "---", "", "## 2. Summary Statistics", "", "| Metric | Value |", "|---|---|"]);
        foreach (var (k, v) in SummaryRows(s)) L.Add($"| {Title(k)} | {v} |");
        L.AddRange(["", "---", ""]);
        var gaps = OutsideGapStats(t, valueColumn);
        if (gaps.Count > 0)
        {
            L.Add($"## 2b. Outside temperature ({t.Reference?.Label ?? "Outside temperature"})");
            L.AddRange(["", "Gap = outside temperature − measured value, over the readings that have an outside temperature.", ""]);
            L.Add("| Site / sensor | Readings with outside temp | Outside avg | Value avg | Avg gap | Largest gap (when) | Smallest gap (when) | Outside warmer |");
            L.Add("|---|---|---|---|---|---|---|---|");
            static string F1(double v) => v.ToString("F1", Inv);
            static string Sg(double v) => (v >= 0 ? "+" : "") + v.ToString("F1", Inv);
            foreach (var x in gaps)
            {
                var u = x.Unit;
                L.Add($"| {x.Label} | {N0(x.Readings)} | {F1(x.OutsideMean)} {u} | {F1(x.ValueMean)} {u} | {Sg(x.MeanGap)} {u} | {Sg(x.MaxGap)} {u} ({x.MaxTime}) | " +
                      $"{Sg(x.MinGap)} {u} ({x.MinTime}) | {x.OutsideWarmerPct.ToString("F0", Inv)}% of the time |");
            }
            L.Add("");
            foreach (var x in gaps)
            {
                if (x.Correlation is not { } r) continue;
                string strength = Math.Abs(r) < 0.4 ? "weakly" : Math.Abs(r) < 0.7 ? "moderately" : "closely";
                string how = Math.Abs(r) < 0.2 ? "hardly follows" : r > 0 ? $"{strength} follows" : $"{strength} moves against";
                L.Add($"- {x.Label}: the value {how} the outside temperature (correlation {(r >= 0 ? "+" : "")}{r.ToString("F2", Inv)})" +
                      (Math.Abs(r) < 0.2 ? " - it looks driven by its schedule or setpoint rather than the weather; a hypothesis to check, not a conclusion." : "."));
            }
            if (gaps.Count < Math.Max(1, ReportCharts.SeriesBlocks(t).Count)) L.Add("- Sites without an outside temperature in the file are not included.");
            L.AddRange(["", "---", ""]);
        }
        L.AddRange(["## 3. Findings", ""]);
        L.AddRange(findings.Select(x => $"- {x}"));
        L.AddRange(["", "---", "", "## 4. Recommendations", ""]);
        L.AddRange(recs.Select(x => $"- {x}"));
        L.AddRange(["", "---", "", "*This report was generated automatically from the same analysis engine (`app/services/extreme_change_engine.py`) used elsewhere in this application.*"]);
        return string.Join("\n", L);
    }

    // ------------------------------------------------------------------ markdown -> blocks
    public sealed record Block(string Kind, string Text = "", List<List<string>>? Rows = null);

    [GeneratedRegex(@"^:?-{3,}:?$")] private static partial Regex DashCell();

    /// <summary>parse_markdown: only what Markdown() writes.</summary>
    public static List<Block> Parse(string md)
    {
        var blocks = new List<Block>();
        List<List<string>>? table = null;
        foreach (var raw in md.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('|'))
            {
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (cells.Where(c => c.Length > 0).All(c => DashCell().IsMatch(c))) continue;
                if (table is null) { table = []; blocks.Add(new Block("table", Rows: table)); }
                table.Add(cells);
                continue;
            }
            table = null;
            var s = line.Trim();
            if (s.Length == 0) continue;
            if (s.StartsWith("# ")) blocks.Add(new Block("title", s[2..].Trim()));
            else if (s.StartsWith("### ")) blocks.Add(new Block("subtitle", s[4..].Trim()));
            else if (s.StartsWith("## ")) blocks.Add(new Block("h2", s[3..].Trim()));
            else if (s == "---") blocks.Add(new Block("rule"));
            else if (s.StartsWith("![")) blocks.Add(new Block("chart"));
            else if (s.StartsWith("- ")) blocks.Add(new Block("bullet", s[2..].Trim()));
            else if (s.StartsWith('*') && s.EndsWith('*') && s.Length > 2) blocks.Add(new Block("note", s.Trim('*').Trim()));
            else blocks.Add(new Block("text", s));
        }
        return blocks;
    }

    /// <summary>plain(): inline marks removed (Excel cells).</summary>
    public static string Plain(string text) => Regex.Replace(Regex.Replace(text, "`([^`]+)`", "$1"), @"\*\*([^*]+)\*\*", "$1");

    public const string Blue = "2F6FED", HeadFill = "1F3B57", AltFill = "F3F6FA", LineColor = "D5DBE1";

    /// <summary>build_docx: the report as Word, the chart as a native Word chart.</summary>
    public static DocxBuilder BuildDocx(string markdown, ChartSpec? chart, string heading = "")
    {
        var B = new DocxBuilder(0.9, 0.8);
        if (heading.Length > 0) B.Para(DocxBuilder.Inline(heading, 10, Blue, bold: true));
        foreach (var blk in Parse(markdown))
        {
            switch (blk.Kind)
            {
                case "title": B.Para(DocxBuilder.Inline(blk.Text, 20, DocxBuilder.Graphite, bold: true), spaceAfterPt: 2, htmlTag: "div class='title'", keepNext: true); break;
                case "subtitle": B.Para(DocxBuilder.Inline(blk.Text, 11, DocxBuilder.Muted)); break;
                case "note": B.Para(DocxBuilder.Inline(blk.Text, 9.5, DocxBuilder.Muted, italic: true)); break;
                case "h2": B.Para(DocxBuilder.Inline(blk.Text, 14, Blue, bold: true), spaceBeforePt: 10, htmlTag: "h2", keepNext: true); break;
                case "rule": B.Rule(); break;
                case "bullet": B.BulletRuns(DocxBuilder.Inline(blk.Text)); break;
                case "chart": if (chart is not null) B.Chart(chart with { WidthIn = 6.7, HeightIn = Math.Max(chart.HeightIn, 3.4) }); break;
                case "table":
                {
                    var rows = blk.Rows!;
                    int ncol = rows.Max(r => r.Count);
                    double w = B.TextWidthIn / ncol;
                    var cells = rows.Select((r, i) => (IReadOnlyList<List<DocxBuilder.Run>>)Enumerable.Range(0, ncol).Select(j =>
                    {
                        string txt = (j < r.Count ? r[j] : "").Replace("<br>", "\n");
                        return i == 0 ? DocxBuilder.Inline(txt, 10, "FFFFFF", bold: true) : DocxBuilder.Inline(txt, 10, bold: j == 0);
                    }).ToList()).ToList();
                    B.TableRuns(cells, Enumerable.Repeat(w, ncol).ToList(), (i, _) => i == 0 ? HeadFill : i % 2 == 0 ? AltFill : null);
                    break;
                }
                default: B.Para(DocxBuilder.Inline(blk.Text)); break;
            }
        }
        return B;
    }

    [GeneratedRegex(@"^-?[\d,]+(\.\d+)?$")] private static partial Regex NumberText();

    /// <summary>build_xlsx: a Report tab (all sections + the chart) and, when asked, a Data tab with every reading.</summary>
    public static XlsxBuilder BuildXlsx(string markdown, ChartSpec? chart, AnalysisTable? table, bool includeData, string heading = "",
                                        IReadOnlyList<(string Name, Func<int, object?> Value)>? extraColumns = null)
    {
        var wb = new XlsxBuilder();
        var ws = wb.AddSheet("Report");
        ws.ShowGridLines = false;
        ws.Width("A", 46);
        ws.Width("B", 70);
        var box = new XStyle { Box = LineColor, Wrap = true, Vertical = "top" };
        var wrap = new XStyle { Wrap = true, Vertical = "top" };
        int r = 1;
        if (heading.Length > 0) ws.Set(r++, 1, heading, new XStyle { Bold = true, Color = Blue, Size = 10 });
        foreach (var blk in Parse(markdown))
        {
            switch (blk.Kind)
            {
                case "title": ws.Set(r++, 1, Plain(blk.Text), new XStyle { Bold = true, Size = 18, Color = "1F2A33" }); break;
                case "subtitle":
                case "note": ws.Set(r++, 1, Plain(blk.Text), new XStyle { Italic = blk.Kind == "note", Size = 10, Color = "5D6975" }); break;
                case "h2": r++; ws.Set(r++, 1, Plain(blk.Text), new XStyle { Bold = true, Size = 13, Color = Blue }); break;
                case "rule": break;
                case "bullet":
                    ws.Merge(r, 1, r, 2);
                    ws.Set(r, 1, "• " + Plain(blk.Text), wrap);
                    ws.Height(r, Math.Max(15, 15 * (blk.Text.Length / 120 + 1)));
                    r++;
                    break;
                case "chart":
                    if (chart is not null)
                    {
                        ws.Chart(chart, r, 1, 900, 412);
                        r += 412 / 20 + 2;
                    }
                    break;
                case "table":
                    for (int i = 0; i < blk.Rows!.Count; i++)
                    {
                        var row = blk.Rows[i];
                        for (int j = 0; j < Math.Min(2, row.Count); j++)
                        {
                            string val = Plain(row[j]);
                            object v = val;
                            if (i > 0 && j == 1 && NumberText().IsMatch(val) && double.TryParse(val.Replace(",", ""), NumberStyles.Float, Inv, out var num)) v = num;
                            var st = box;
                            if (i == 0) st = box with { Bold = true, Color = "FFFFFF", Fill = HeadFill };
                            else if (i % 2 == 0) st = box with { Fill = AltFill };
                            if (i > 0 && j == 0) st = st with { Bold = true };
                            ws.Set(r, j + 1, v is string sv ? sv.Replace("<br>", "\n") : v, st);
                        }
                        r++;
                    }
                    r++;
                    break;
                default: ws.Set(r++, 1, Plain(blk.Text), wrap); break;
            }
        }
        if (includeData && table is { Count: > 0 }) DataSheet(wb, table, extraColumns);
        return wb;
    }

    static readonly string[] DateColumns = ["Timestamp", "EventStartTime", "EventEndTime"];

    /// <summary>The Data tab: every reading with the analysis columns (the engine's column order, Timestamp and Value first).</summary>
    public static void DataSheet(XlsxBuilder wb, AnalysisTable t, IReadOnlyList<(string Name, Func<int, object?> Value)>? extra = null)
    {
        var ws = wb.AddSheet("Data");
        var cols = AnalysisTable.ColumnOrder.Select(c => (Name: c, Value: (Func<int, object?>)(i => DataValue(t, c, i)))).ToList();
        if (extra is not null) cols.AddRange(extra);
        var head = new XStyle { Bold = true, Color = "FFFFFF", Fill = HeadFill };
        for (int c = 0; c < cols.Count; c++)
        {
            ws.Set(1, c + 1, cols[c].Name, head);
            ws.Width(c + 1, cols[c].Name == "Timestamp" ? 20 : Math.Max(10, Math.Min(28, cols[c].Name.Length + 2)));
        }
        var styles = cols.Select(c => DateColumns.Contains(c.Name) ? new XStyle { NumberFormat = "yyyy-mm-dd hh:mm:ss" } : null).ToArray();
        var rows = new object?[t.Count][];
        for (int i = 0; i < t.Count; i++)
        {
            var row = new object?[cols.Count];
            for (int c = 0; c < cols.Count; c++) row[c] = cols[c].Value(i);
            rows[i] = row;
        }
        ws.Rows(2, rows, styles);
        ws.Freeze = (2, 1);
        ws.AutoFilter = $"A1:{ChartSpec.Letters(cols.Count - 1)}{t.Count + 1}";
    }

    static object? DataValue(AnalysisTable t, string col, int i)
    {
        object? v = col switch
        {
            "Timestamp" => t.Timestamp.Times is { } ts ? ts[i] : t.Timestamp.Numbers is { } nums ? nums[i] : t.Timestamp.Labels?[i],
            "EventStartTime" => t.EventStartRow[i] >= 0 && t.Timestamp.Times is { } ts2 ? ts2[t.EventStartRow[i]] : (object?)t.EventStartText(i),
            "EventEndTime" => t.EventEndRow[i] >= 0 && t.Timestamp.Times is { } ts3 ? ts3[t.EventEndRow[i]] : (object?)t.EventEndText(i),
            _ => t.Cell(col, i),
        };
        return v switch { double d when !double.IsFinite(d) => null, DateTime dt => dt, _ => v };
    }
}
