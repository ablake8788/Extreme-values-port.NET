using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Trends;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Reports;

/// <summary>Reading the calculated JSON (insights, facts) the way the Python report code reads its dicts.</summary>
public static class Pj
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static JsonObject O(JsonNode? n, string key) => n?[key] as JsonObject ?? [];
    public static JsonArray A(JsonNode? n, string key) => n?[key] as JsonArray ?? [];
    public static IEnumerable<JsonObject> Objs(JsonNode? n, string key) => A(n, key).OfType<JsonObject>();

    static double Num(JsonValue v) => v.TryGetValue<double>(out var d) ? d : v.TryGetValue<int>(out var i) ? i : v.TryGetValue<long>(out var l) ? l
        : v.TryGetValue<float>(out var f) ? f : v.TryGetValue<decimal>(out var m) ? (double)m : v.TryGetValue<JsonElement>(out var e) ? e.GetDouble() : double.NaN;

    public static bool IsNumber(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number;

    public static double? D(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        return v.GetValueKind() switch
        {
            JsonValueKind.Number => Num(v),
            JsonValueKind.String when double.TryParse(v.GetValue<string>(), NumberStyles.Float, Inv, out var d) => d,
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => null,
        };
    }

    /// <summary>Python truthiness of a value.</summary>
    public static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonObject o => o.Count > 0,
        JsonArray a => a.Count > 0,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.False or JsonValueKind.Null => false,
            JsonValueKind.Number => Num(v) != 0,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            _ => true,
        },
        _ => true,
    };

    static bool IsIntegral(JsonValue v)
    {
        if (v.TryGetValue<int>(out _) || v.TryGetValue<long>(out _)) return true;
        if (v.TryGetValue<double>(out _) || v.TryGetValue<float>(out _) || v.TryGetValue<decimal>(out _)) return false;
        if (v.TryGetValue<JsonElement>(out var e)) return e.ValueKind == JsonValueKind.Number && !e.GetRawText().Contains('.') && !e.GetRawText().Contains('e', StringComparison.OrdinalIgnoreCase);
        return false;
    }

    static long Int(JsonValue v) => v.TryGetValue<int>(out var i) ? i : v.TryGetValue<long>(out var l) ? l
        : v.TryGetValue<JsonElement>(out var e) ? e.GetInt64() : (long)D(v)!.Value;

    /// <summary>str(x) as Python prints it: 5 -> "5", 5.0 -> "5.0", None -> "None", True -> "True".</summary>
    public static string Str(JsonNode? n)
    {
        if (n is null) return "None";
        if (n is JsonValue v)
            switch (v.GetValueKind())
            {
                case JsonValueKind.String: return v.GetValue<string>();
                case JsonValueKind.True: return "True";
                case JsonValueKind.False: return "False";
                case JsonValueKind.Number:
                    return IsIntegral(v) ? Int(v).ToString(Inv) : Py.FloatRepr(D(v)!.Value);
            }
        return n.ToJsonString();
    }

    /// <summary>str(x or "") - the empty string for a missing value.</summary>
    public static string S(JsonNode? n) => n is null ? "" : Str(n);

    /// <summary>f"{x:g}"</summary>
    public static string G(JsonNode? n) => D(n) is { } d ? Py.FormatG(d) : "None";

    /// <summary>_num(v, n) of the report modules: "-" for None, 1,234 from 1000 up, else n decimals.</summary>
    public static string Num(JsonNode? n, int dec = 2)
    {
        if (n is null) return "-";
        if (D(n) is not { } v) return Str(n);
        return Math.Abs(v) >= 1000 ? Stats.Fixed(v, 0) : Stats.Fixed(v, dec);
    }

    public static string Num(double? v, int dec = 2) => v is null ? "-" : Math.Abs(v.Value) >= 1000 ? Stats.Fixed(v.Value, 0) : Stats.Fixed(v.Value, dec);

    /// <summary>Calculated values (dictionaries, lists, numbers) as JSON nodes that remember whether a number
    /// was a whole number or a float, so str() prints 15.0 as "15.0" as Python does.</summary>
    public static JsonNode? ToNode(object? o) => o switch
    {
        null => null,
        JsonNode n => n.DeepClone(),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        double d => double.IsFinite(d) ? JsonValue.Create(d) : null,
        float f => float.IsFinite(f) ? JsonValue.Create((double)f) : null,
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        decimal m => JsonValue.Create((double)m),
        DateTime t => JsonValue.Create(Py.TimestampStr(t)),
        System.Collections.IDictionary dict => ToObject(dict),
        System.Collections.IEnumerable e => new JsonArray(e.Cast<object?>().Select(ToNode).ToArray()),
        _ => System.Text.Json.JsonSerializer.SerializeToNode(o),
    };

    static JsonObject ToObject(System.Collections.IDictionary dict)
    {
        var o = new JsonObject();
        foreach (System.Collections.DictionaryEntry kv in dict) o[Convert.ToString(kv.Key, Inv)!] = ToNode(kv.Value);
        return o;
    }
}
