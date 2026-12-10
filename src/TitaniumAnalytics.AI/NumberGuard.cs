using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TitaniumAnalytics.AI;

/// <summary>
/// The guardrail of every AI text (Python: report_ai._numbers_in / allowed_numbers / _ok / verify):
/// a sentence that contains a number not found in the facts (or the reference document) is removed.
/// Small counts 0-31 and the years 2020-2040 are always allowed; numbers within 0.011 of an allowed
/// number pass (rounding).
/// </summary>
public static partial class NumberGuard
{
    [GeneratedRegex(@"(?<![\w.])-?\d[\d,]*(?:\.\d+)?")] private static partial Regex NumRx();
    [GeneratedRegex(@"(?<=[.!?])\s+")] private static partial Regex SentenceRx();

    public static HashSet<double> NumbersIn(string? text)
    {
        var set = new HashSet<double>();
        foreach (Match m in NumRx().Matches(text ?? ""))
            if (double.TryParse(m.Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                set.Add(Core.Util.Py.RoundPy(Math.Abs(d), 2));
        return set;
    }

    /// <summary>
    /// Numbers that may appear: everything in the facts JSON and the reference text, plus small counts and years.
    /// The JSON is written like Python's json.dumps (", " / ": " separators, non-ASCII escaped) so the same numbers are found.
    /// </summary>
    public static HashSet<double> Allowed(object facts, string? referenceText)
    {
        string json = JsonSerializer.Serialize(facts, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default });
        var allowed = NumbersIn(json);
        allowed.UnionWith(NumbersIn(referenceText));
        for (int i = 0; i < 32; i++) allowed.Add(i);
        for (int y = 2020; y <= 2040; y++) allowed.Add(y);
        return allowed;
    }

    public static bool Ok(string sentence, HashSet<double> allowed)
    {
        foreach (var n in NumbersIn(sentence))
        {
            if (allowed.Contains(n)) continue;
            if (allowed.Any(a => Math.Abs(n - a) <= 0.011)) continue;
            return false;
        }
        return true;
    }

    public static string[] Sentences(string text) => SentenceRx().Split(text.Trim());

    /// <summary>Removes unverified sentences from every string in a JSON tree; returns the removed sentences.</summary>
    public static (JsonElement Clean, List<string> Removed) Verify(JsonElement content, HashSet<double> allowed)
    {
        var removed = new List<string>();
        object? Clean(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String:
                    var kept = new List<string>();
                    foreach (var p in Sentences(e.GetString() ?? ""))
                        if (Ok(p, allowed)) kept.Add(p); else removed.Add(p);
                    return string.Join(" ", kept);
                case JsonValueKind.Array:
                    return e.EnumerateArray().Select(Clean)
                            .Where(x => !(x is null || (x is string s && s == "") || (x is Dictionary<string, object?> d && d.Count == 0)
                                          || (x is List<object?> l && l.Count == 0))).ToList();
                case JsonValueKind.Object:
                    return e.EnumerateObject().ToDictionary(p => p.Name, p => Clean(p.Value));
                default:
                    return e.Clone();
            }
        }
        var cleaned = Clean(content);
        return (JsonSerializer.SerializeToElement(cleaned), removed);
    }
}
