using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TitaniumAnalytics.AI;

/// <summary>The wording of a report (Python: report_ai.ReportText).</summary>
public sealed record ReportText(JsonObject Content, string Source, string Model = "", List<string>? RemovedSentences = null, string Note = "")
{
    public List<string> Removed => RemovedSentences ?? [];
}

/// <summary>
/// Port of report_ai.py: asks the model for the wording of a results report from the calculated facts and
/// the reference document (Titanium_analytics.docx). Tables are always filled from the facts, never from AI;
/// AI sentences with numbers that are not in the facts are removed; causes may only be hypotheses; without
/// a key (or on a failure) plain built-in wording is used so a report is always produced.
/// </summary>
public sealed partial class ReportAi(IChatModel? model)
{
    public const string SystemPrompt = """
        You write building-operations analysis reports for Titanium Analytics.
        You receive FACTS (computed by a deterministic analysis engine) and a REFERENCE
        document that describes Titanium's method (Extremes, Changes, Volatility) and
        its abnormality report format. Write clear, plain-English wording for a
        building manager.

        Hard rules:
        1. Use only numbers, dates and times that appear in FACTS (or, in the market
           review, in REFERENCE). Never compute, estimate or invent a new number.
        2. Never state a cause as fact. Causes are hypotheses to investigate, written
           as "This pattern fits ... - a hypothesis to check, not a conclusion."
        3. Do not soften or omit unfavourable findings (e.g. many false flags).
        4. Be concise. Bullets are single sentences.
        5. Return ONLY a JSON object with exactly these keys:
        {
         "summary_bullets": [3 to 4 strings],
         "normal_behavior": "one short paragraph about the typical daily cycle",
         "abnormality_notes": [one object per FACTS.abnormalities item, same order:
             {"title": "short title", "context": ["1-3 bullets"], "hypothesis": "one sentence"}],
         "gap_note": "one sentence about data gaps, or empty string",
         "minor_observations": ["bullets"],
         "changes": ["2-4 bullets"],
         "volatility": ["2-4 bullets"],
         "trends": ["2-5 bullets from FACTS.trends: year-on-year changes, rising up/down swings or daily swing, stuck or missing data, early warnings from the next-day expected range; [] if FACTS.trends is missing or not available"],
         "outside_temperature": ["3-6 bullets from FACTS.outside_temperature: how much of the period and which sites it covers (say plainly when coverage is low or a site has none), the gap between outside and the measured value (average, largest and smallest with times, by time of day, day vs night), how closely the value follows the outside temperature (correlation, relationship, value_change_per_degree_outside), whether extremes are more common when it is hottest or coolest outside, and the outside temperature during each abnormality (warmer or cooler than usual) - weather as a possible driver is a hypothesis to check, not a conclusion; [] if FACTS.outside_temperature is null"],
         "flags_explanation": "one paragraph: why the engine flagged what it did",
         "recommendations_operations": [{"title": "...", "text": "..."}],
         "recommendations_analytics": [{"title": "...", "text": "..."}],
         "market_review": [{"promise": "...", "today": "...", "after": "..."}],
         "market_note": "one or two sentences",
         "limitations": ["2-4 bullets"]
        }
        """;

    public static readonly string[] Keys =
    [
        "summary_bullets", "normal_behavior", "abnormality_notes", "gap_note", "minor_observations", "changes", "volatility",
        "trends", "outside_temperature", "flags_explanation", "recommendations_operations", "recommendations_analytics",
        "market_review", "market_note", "limitations",
    ];
    static readonly HashSet<string> TextKeys = ["normal_behavior", "gap_note", "flags_explanation", "market_note"];

    [GeneratedRegex(@"^```(?:json)?|```$", RegexOptions.Multiline)] private static partial Regex Fence();

    public async Task<ReportText> WriteReportTextAsync(JsonObject facts, string referenceText, CancellationToken ct = default)
    {
        if (model is null)
            return new ReportText(BuiltinText(facts), "built-in",
                Note: "AI wording not used: no OpenAI API key is set ([openai] api_key in config.local.ini).");
        JsonObject raw;
        try
        {
            string user = "FACTS (JSON):\n" + facts.ToJsonString() + "\n\nREFERENCE DOCUMENT:\n"
                          + (string.IsNullOrEmpty(referenceText) ? "(not provided)" : referenceText[..Math.Min(15000, referenceText.Length)]);
            string text = await model.CompleteAsync(SystemPrompt, user, jsonObject: true, ct);
            raw = JsonNode.Parse(Fence().Replace(text.Trim(), "")) as JsonObject
                  ?? throw new AiException("OpenAI returned an unexpected answer.");
        }
        catch (AiException ex) { return new ReportText(BuiltinText(facts), "built-in", Note: $"AI wording not used: {ex.Message}"); }
        catch (JsonException) { return new ReportText(BuiltinText(facts), "built-in", Note: "AI wording not used: OpenAI returned an answer that was not valid JSON."); }

        var content = new JsonObject();
        foreach (var k in Keys) content[k] = raw[k]?.DeepClone() ?? (TextKeys.Contains(k) ? JsonValue.Create("") : new JsonArray());
        var (clean, removed) = NumberGuard.Verify(JsonSerializer.SerializeToElement(content), NumberGuard.Allowed(facts, referenceText));
        var verified = JsonNode.Parse(clean.GetRawText())!.AsObject();
        var fallback = BuiltinText(facts);
        foreach (var k in Keys)
        {
            var v = verified[k];
            bool empty = v is null || (v is JsonValue jv && jv.TryGetValue<string>(out var s) && s == "") || (v is JsonArray a && a.Count == 0);
            if (empty && k is not ("gap_note" or "market_review" or "market_note")) verified[k] = fallback[k]?.DeepClone();
        }
        return new ReportText(verified, "openai", model.ModelName, removed);
    }

    // ------------------------------------------------------------------ built-in wording
    /// <summary>The value as Python's f-string shows it (numbers in their shortest form).</summary>
    static string F(JsonNode? n)
    {
        if (n is null) return "None";
        if (n is not JsonValue v) return n.ToJsonString();
        if (v.GetValueKind() == JsonValueKind.Number)
        {
            // a value made in C# keeps its type (double 15.0 prints "15.0" as in Python); one parsed from text goes by its digits
            if (v.TryGetValue<double>(out var dv)) return Core.Util.Py.FloatRepr(dv);
            if (v.TryGetValue<float>(out var fv)) return Core.Util.Py.FloatRepr(fv);
            string raw = v.ToJsonString();
            return raw.IndexOfAny(['.', 'e', 'E']) >= 0 ? Core.Util.Py.FloatRepr(Num(v)) : raw;
        }
        if (v.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return v.GetValue<bool>() ? "True" : "False";
        return v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
    static double Num(JsonNode? n) => n is not JsonValue v ? double.NaN
        : v.TryGetValue<double>(out var d) ? d : v.TryGetValue<int>(out var i) ? i : v.TryGetValue<long>(out var l) ? l
        : v.TryGetValue<float>(out var f) ? f : v.TryGetValue<decimal>(out var m) ? (double)m
        : v.TryGetValue<JsonElement>(out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : double.NaN;
    static string Abs(JsonNode? n) => n is JsonValue v && (v.TryGetValue<int>(out _) || v.TryGetValue<long>(out _)
        || v.TryGetValue<JsonElement>(out var e) && e.ValueKind == JsonValueKind.Number && e.GetRawText().IndexOfAny(['.', 'e', 'E']) < 0)
        ? Math.Abs((long)Num(n)).ToString(CultureInfo.InvariantCulture) : F(JsonValue.Create(Math.Abs(Num(n))));
    static string Thousands(JsonNode? n) => ((long)Num(n)).ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>Plain wording for FACTS.outside_temperature (Python: outside_bullets).</summary>
    public static List<string> OutsideBullets(JsonObject f)
    {
        var o = f["outside_temperature"] as JsonObject;
        if (o is null || o.Count == 0) return [];
        string u = f["units"]?.ToString() ?? "";
        var outList = new List<string>
        {
            $"Outside temperature ({F(o["column"])}) is known for {Thousands(o["readings_with_value"])} of {Thousands(o["readings_total"])} readings " +
            $"({F(o["coverage_pct"])}%), from {F(o["first_reading"])} to {F(o["last_reading"])}; it ranged {F(o["min"])}-{F(o["max"])}{u} " +
            $"(average {F(o["mean"])}{u}).",
        };
        var missing = (o["per_site"] as JsonArray ?? []).Where(p => Num(p!["readings_with_outside"]) == 0).Select(p => F(p!["site"])).ToList();
        if (missing.Count > 0) outList.Add($"No outside temperature for {string.Join(", ", missing)}, so nothing can be said about the weather there.");
        if (o["gap_mean"] is not null)
            outList.Add($"Outside minus measured value: average {F(o["gap_mean"])}{u}, largest {F(o["gap_max"])}{u} at {F(o["gap_max_time"])}, " +
                        $"smallest {F(o["gap_min"])}{u} at {F(o["gap_min_time"])}; outside was warmer {F(o["outside_warmer_pct"])}% of the time.");
        if (o["gap_day"] is not null && o["gap_night"] is not null)
            outList.Add($"The gap averages {F(o["gap_day"])}{u} by day and {F(o["gap_night"])}{u} at night" +
                        (o["largest_gap_hour"] is not null ? $"; it is largest around hour {F(o["largest_gap_hour"])} and smallest around hour {F(o["smallest_gap_hour"])}." : "."));
        if (o["correlation_with_value"] is not null)
        {
            string rel = F(o["relationship"]);
            string verb = Num(o["correlation_with_value"]) > 0 ? "follows" : "moves against";
            if (rel is "weak" or "moderate" or "strong")
                outList.Add($"The value {verb} the outside temperature {rel}ly (correlation {F(o["correlation_with_value"])})" +
                            (o["value_change_per_degree_outside"] is not null ? $", about {F(o["value_change_per_degree_outside"])}{u} per degree outside." : "."));
            else
                outList.Add($"The value hardly follows the outside temperature (correlation {F(o["correlation_with_value"])}): " +
                            "it looks driven by its schedule or setpoint rather than the weather - a hypothesis to check, not a conclusion.");
        }
        if (o["extreme_pct_when_outside_hottest_quarter"] is not null)
            outList.Add($"Extreme readings: {F(o["extreme_pct_when_outside_hottest_quarter"])}% when it was hottest outside " +
                        $"(from {F(o["hottest_quarter_from"])}{u}), {F(o["extreme_pct_when_outside_coolest_quarter"])}% when coolest " +
                        $"(up to {F(o["coolest_quarter_to"])}{u}), against {F(o["extreme_pct_all"])}% overall.");
        foreach (var a in (o["abnormalities_with_outside"] as JsonArray ?? []).Take(3))
        {
            string word = Num(a!["outside_vs_period_mean"]) > 0 ? "warmer" : "cooler";
            outList.Add($"During the {F(a["direction"])}-typical period {F(a["start"])} to {F(a["end"])} it averaged {F(a["outside_mean"])}{u} outside, " +
                        $"{Abs(a["outside_vs_period_mean"])}{u} {word} than usual.");
        }
        return outList;
    }

    /// <summary>Plain wording built from the facts (Python: builtin_text).</summary>
    public static JsonObject BuiltinText(JsonObject f)
    {
        string u = f["units"]?.ToString() ?? "";
        var fl = f["engine_flags"]!; var cyc = f["daily_cycle"]!; var ch = f["changes"]!; var vol = f["volatility"]!;
        var comp = f["window_comparison"] as JsonArray ?? [];
        var abn = f["abnormalities"] as JsonArray ?? [];
        var gaps = f["data_gaps"] as JsonArray ?? [];
        var s = new JsonArray();
        if (gaps.Count > 0)
        {
            var g = gaps[0]!;
            s.Add($"Data gap: no readings from {F(g["start"])} to {F(g["end"])} ({F(g["duration"])}).");
        }
        foreach (var a in abn.Take(2))
            s.Add($"{Cap(F(a!["direction"]))} typical from {F(a["start"])} to {F(a["end"])} ({F(a["duration"])}), up to {Abs(a["peak_deviation"])}{u} from typical.");
        if (comp.Count == 2)
            s.Add($"The engine flagged {F(comp[0]!["events"])} events with a {F(comp[0]!["hours"])}-hour baseline; " +
                  $"with a {F(comp[1]!["hours"])}-hour baseline the same data gives {F(comp[1]!["events"])}.");
        if (s.Count == 0) s.Add("No substantial abnormality was found against the typical daily cycle.");
        var notes = new JsonArray(abn.Select(a => (JsonNode)new JsonObject
        {
            ["title"] = $"{Cap(F(a!["direction"]))} typical for this time of day",
            ["context"] = new JsonArray($"Observed {F(a["observed_range"])}{u} where {F(a["typical_range"])}{u} is typical."),
            ["hypothesis"] = "Check schedules, overrides and equipment logs for this period - a hypothesis to check, not a conclusion.",
        }).ToArray());
        var trans = (cyc["transition_hours"] as JsonArray ?? []).Select(h => F(h));
        var volList = new JsonArray($"Daily variability of changes stays between {F(vol["daily_step_std_min"])} and {F(vol["daily_step_std_max"])}{u}.");
        foreach (var d in vol["unstable_days"] as JsonArray ?? []) volList.Add($"{F(d!["date"])} had {F(d["reversals_per_100"])} reversals per 100 readings.");
        var trends = new JsonArray(((f["trends"] as JsonObject)?["signals"] as JsonArray ?? []).Take(5).Select(x => (JsonNode)JsonValue.Create(F(x!["text"]))!).ToArray());
        var ops = new JsonArray(new JsonObject { ["title"] = "Review the abnormal periods", ["text"] = "Check schedules, overrides and equipment logs for the periods listed." });
        if (gaps.Count > 0) ops.Add(new JsonObject { ["title"] = "Check the data gap", ["text"] = "Find the cause and alert on missing data." });
        return new JsonObject
        {
            ["summary_bullets"] = s,
            ["normal_behavior"] = $"The typical daily swing is {F(cyc["daily_swing_min"])}-{F(cyc["daily_swing_max"])}{u}; " +
                                  $"schedule transitions happen around hours {string.Join(", ", trans)}.",
            ["abnormality_notes"] = notes,
            ["gap_note"] = gaps.Count > 0 ? "Readings resumed after the gap." : "",
            ["minor_observations"] = new JsonArray((f["minor_observations"] as JsonArray ?? []).Select(m =>
                (JsonNode)JsonValue.Create($"{F(m!["start"])}: {F(m["direction"])} typical for {F(m["duration"])} (up to {Abs(m["peak_deviation"])}{u}).")!).ToArray()),
            ["changes"] = new JsonArray(
                $"Typical fastest change: {F(ch["typical_fastest_drop"])}{u} down, {F(ch["typical_fastest_rise"])}{u} up per reading.",
                $"{F(ch["abnormal_change_in_transition_pct"])}% of abnormal-change flags fall in schedule transition hours."),
            ["volatility"] = volList,
            ["trends"] = trends,
            ["outside_temperature"] = new JsonArray(OutsideBullets(f).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["flags_explanation"] = $"{F(fl["extreme_in_transition_pct"])}% of extreme flags ({F(fl["extreme_in_transition_hours"])} of " +
                                    $"{F(fl["extreme_readings"])}) fall in schedule transition hours, and {F(fl["extreme_with_tiny_variability"])} " +
                                    "came from periods with almost no variability.",
            ["recommendations_operations"] = ops,
            ["recommendations_analytics"] = new JsonArray(
                new JsonObject { ["title"] = "Use a daily baseline", ["text"] = "A window covering one day avoids flagging the normal cycle." },
                new JsonObject { ["title"] = "Add a variability floor", ["text"] = "At least one sensor step, so a single tick cannot trigger an extreme." }),
            ["market_review"] = new JsonArray(),
            ["market_note"] = "",
            ["limitations"] = new JsonArray("Causes are hypotheses for investigation.", "The typical baseline uses only the period in this file."),
        };
    }
}

/// <summary>
/// "Ask AI about this analysis" (Python: ask_ai.py): answers a question from the calculated facts only
/// (never the raw readings), with the same number check. Without a key a short built-in answer lists
/// the main signals.
/// </summary>
public sealed partial class AskAi(IChatModel? model)
{
    public const string AskPrompt = """
        You answer questions about a building sensor analysis for Titanium Analytics.
        You receive FACTS (JSON) calculated by a deterministic analysis engine: the engine summary,
        the typical daily cycle and abnormalities, and TRENDS (monthly figures, a next-day expected
        range, early warnings and signals). When the file has an outside temperature, FACTS.facts.outside_temperature
        holds its coverage, the gap between outside and the measured value (overall, by hour, day vs night),
        how closely the value follows it, extremes on the hottest and coolest readings, and the outside
        temperature during each abnormality - use it for questions about weather or outside temperature,
        and say plainly when its coverage is too low to conclude anything.

        Rules:
        1. Use only numbers, dates and times that appear in FACTS. Never calculate or estimate a new number.
        2. Never state a cause as fact; write causes as "a hypothesis to check".
        3. If FACTS do not contain the answer, say so in one sentence and say which analysis or data would answer it.
        4. Plain English for a building manager. At most 150 words. Short paragraphs or bullets starting with "- ".
        5. Answer only the question; do not repeat it.
        """;

    [GeneratedRegex("outside|outdoor|weather|ambient|gap", RegexOptions.IgnoreCase)] private static partial Regex OutsideRx();

    static Dictionary<string, object?> Builtin(string question, JsonObject facts, string note)
    {
        var f = facts["facts"] as JsonObject;
        if (f?["outside_temperature"] is JsonObject && OutsideRx().IsMatch(question))
        {
            var withUnits = (JsonObject)f.DeepClone();
            withUnits["units"] = facts["units"]?.ToString() ?? "";
            var lines = new List<string> { "AI answers are not available (" + note + "). What the analysis shows about the outside temperature:" };
            lines.AddRange(ReportAi.OutsideBullets(withUnits).Select(b => "- " + b));
            return new() { ["answer"] = string.Join("\n", lines), ["source"] = "built-in", ["removed"] = 0, ["note"] = note };
        }
        var sig = ((facts["trends"] as JsonObject)?["signals"] as JsonArray ?? []).Take(5)
                  .Select(x => $"- {x!["title"]}: {x["text"]}").ToList();
        var outLines = new List<string> { "AI answers are not available (" + note + "). Main signals from the analysis:" };
        outLines.AddRange(sig.Count > 0 ? sig : ["- No trend signals were found."]);
        if (facts["engine_summary"] is JsonObject s && s.Count > 0)
            outLines.Add($"- Extreme readings: {s["extreme_periods"]}; Confirmed/Materialized Shift: {s["confirmed_shift_periods"]}.");
        return new() { ["answer"] = string.Join("\n", outLines), ["source"] = "built-in", ["removed"] = 0, ["note"] = note };
    }

    public async Task<Dictionary<string, object?>> AskAsync(string question, JsonObject facts, CancellationToken ct = default)
    {
        question = (question ?? "").Trim();
        if (question.Length > 500) question = question[..500];
        if (question.Length == 0)
            return new() { ["answer"] = "Type a question first.", ["source"] = "built-in", ["removed"] = 0, ["note"] = "" };
        if (model is null) return Builtin(question, facts, "no OpenAI API key is set ([openai] api_key in config.local.ini)");
        string text;
        try { text = await model.CompleteAsync(AskPrompt, "FACTS (JSON):\n" + facts.ToJsonString() + "\n\nQUESTION:\n" + question, false, ct); }
        catch (AiException ex) { return Builtin(question, facts, ex.Message); }
        var allowed = NumberGuard.Allowed(facts, "");
        var kept = new List<string>();
        int removed = 0;
        foreach (var line in text.Replace("\r", "").Split('\n'))
        {
            var parts = NumberGuard.Sentences(line);
            var good = parts.Where(p => NumberGuard.Ok(p, allowed)).ToList();
            removed += parts.Length - good.Count;
            if (good.Count > 0) kept.Add(string.Join(" ", good));
            else if (line.Trim().Length == 0) kept.Add("");
        }
        string answer = string.Join("\n", kept).Trim();
        return new()
        {
            ["answer"] = answer.Length > 0 ? answer : "No answer could be given from the analysis facts.",
            ["source"] = "openai", ["model"] = model.ModelName, ["removed"] = removed,
            ["note"] = removed > 0 ? $"{removed} sentence(s) with numbers not in the analysis were removed." : "",
        };
    }
}
