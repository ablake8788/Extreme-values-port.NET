using System.Text.Json;

/// <summary>Compares two JSON trees: numbers with a relative tolerance of 1e-9, everything else exactly.</summary>
public static class JsonCompare
{
public static int CountLeaves(JsonElement e) => e.ValueKind switch
{
    JsonValueKind.Object => e.EnumerateObject().Sum(p => CountLeaves(p.Value)),
    JsonValueKind.Array => e.EnumerateArray().Sum(CountLeaves),
    _ => 1,
};

public static void CompareJson(JsonElement py, JsonElement cs, string path, List<string> diffs)
{
    if (py.ValueKind == JsonValueKind.Number && cs.ValueKind == JsonValueKind.Number)
    {
        double a = py.GetDouble(), b = cs.GetDouble();
        if (Math.Abs(a - b) > 1e-9 * Math.Max(1, Math.Abs(a))) diffs.Add($"{path}: py={a} cs={b}");
        return;
    }
    if (py.ValueKind != cs.ValueKind && !(py.ValueKind is JsonValueKind.True or JsonValueKind.False && cs.ValueKind is JsonValueKind.True or JsonValueKind.False))
    { diffs.Add($"{path}: py={py} cs={cs}"); return; }
    switch (py.ValueKind)
    {
        case JsonValueKind.Object:
            foreach (var p in py.EnumerateObject())
                if (cs.TryGetProperty(p.Name, out var c)) CompareJson(p.Value, c, $"{path}.{p.Name}", diffs);
                else diffs.Add($"{path}.{p.Name}: missing in C#");
            foreach (var p in cs.EnumerateObject()) if (!py.TryGetProperty(p.Name, out _)) diffs.Add($"{path}.{p.Name}: extra in C#");
            break;
        case JsonValueKind.Array:
            var pa = py.EnumerateArray().ToList(); var ca = cs.EnumerateArray().ToList();
            if (pa.Count != ca.Count) { diffs.Add($"{path}: py has {pa.Count} items, cs {ca.Count}"); break; }
            for (int i = 0; i < pa.Count; i++) CompareJson(pa[i], ca[i], $"{path}[{i}]", diffs);
            break;
        default:
            if (py.ToString() != cs.ToString()) diffs.Add($"{path}: py={py} cs={cs}");
            break;
    }
}

}
