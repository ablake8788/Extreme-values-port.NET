using System.Text.Json;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Trends;

/// <summary>Trends / forecast / equipment health against compute_insights of the Python app.
/// Usage: ParityCheck insights &lt;folder with NAME_insights.json&gt; NAME=data-file [NAME=data-file ...]</summary>
static class InsightsCheck
{
    public static int Run(string[] args)
    {
        string dir = args[0];
        int fails = 0;
        foreach (var spec in args.Skip(1))
        {
            var (name, path) = (spec[..spec.IndexOf('=')], spec[(spec.IndexOf('=') + 1)..]);
            var df = DataLoader.ReadTable(path);
            Dictionary<string, string?>? filters = name == "xlsx" ? new() { ["SensorID"] = "0D67DB89-EC85-4B9B-86D5-25CD90B05CB3" } : null;
            var s = DataLoader.ExtractSeries(df, null, df.Columns[1].Name, filters: filters);
            var r = ExtremeChangeEngine.RunAnalysis(s.Timestamps, s.Values, new ExtremeParams(), new ChangeParams(), new MaterialityWeights(), s.GapTimes);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ins = TrendInsights.Compute(r.Table, "°F");
            long ms = sw.ElapsedMilliseconds;
            var cs = JsonSerializer.SerializeToElement(ins);
            var py = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{name}_insights.json"))).RootElement;
            var diffs = new List<string>();
            JsonCompare.CompareJson(py, cs, "ins", diffs);
            Console.WriteLine(diffs.Count == 0 ? $"ok   {name}: {JsonCompare.CountLeaves(py)} values equal ({ms} ms)"
                                               : $"FAIL {name}: {diffs.Count} differences ({ms} ms)\n      " + string.Join("\n      ", diffs.Take(25)));
            if (diffs.Count > 0) fails++;
        }
        return fails;
    }
}
