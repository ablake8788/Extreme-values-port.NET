using System.Globalization;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Reports.Ooxml;

namespace TitaniumAnalytics.Reports;

/// <summary>qa_report.py - Word document of the "Ask AI about this analysis" questions and their answers.</summary>
public static class QaReport
{
    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    public static DocxBuilder Build(IReadOnlyList<QaItem> qaIn, string location, string units, string sourceName, string valueColumn,
                                    string start, string end, IReadOnlyList<SeriesInfo> series, string buildInfo = "", DateTime? now = null)
    {
        var qa = qaIn.Where(x => x.Question.Trim().Length > 0).ToList();
        string loc = location.Length > 0 ? location : valueColumn, u = units ?? "";
        var B = new DocxBuilder();
        B.TitleBlock("Questions and Answers", "Ask AI about this analysis",
                     $"{loc}{(u.Length > 0 ? $" ({u})" : "")}  |  {Cut(start, 10)} to {Cut(end, 10)}" + (buildInfo.Length > 0 ? $"  |  {buildInfo}" : ""));
        B.Footer($"Questions and answers  |  {loc}");
        var rows = new List<IReadOnlyList<string?>>
        {
            new[] { "Source", sourceName.Length > 0 ? sourceName : "Current analysis" }, new[] { "Series", valueColumn },
            new[] { "Period", $"{Cut(start, 19)} to {Cut(end, 19)}" }, new[] { "Questions", $"{qa.Count} asked" },
            new[] { "Created", (now ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) },
        };
        for (int k = 0; k < series.Count; k++)
        {
            string sid = series[k].SensorId ?? "";
            rows.Add([$"Sensor {k + 1}", (series[k].Group.Length > 0 ? series[k].Group : "-")
                      + (sid.Length > 0 && !sid.EndsWith("IDs") ? $" · SensorID {sid}" : sid.Length > 0 ? $" · {sid}" : "")]);
        }
        B.Kv(rows);
        B.H1("Questions and answers");
        if (qa.Count == 0) B.P("No questions were asked.");
        else B.P("Answers come from the calculated facts of this analysis only; numbers that are not in the facts are removed.", size: 9.5, color: DocxBuilder.Muted, italic: true);
        for (int i = 0; i < qa.Count; i++)
        {
            var x = qa[i];
            B.Paragraph([new DocxBuilder.Run($"Q{i + 1}. ", Bold: true, Size: 11), new DocxBuilder.Run(x.Question.Trim(), Bold: true, Size: 11)]);
            TrendsReport.AnswerLines(B, x.Answer);
            B.P(x.Source == "openai" ? $"Answered by {(x.Model.Length > 0 ? x.Model : "OpenAI")} from the calculated facts" : "Built-in answer", size: 8.5, color: DocxBuilder.Muted, italic: true);
        }
        return B;
    }
}
