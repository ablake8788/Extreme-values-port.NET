using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TitaniumAnalytics.AI;
using TitaniumAnalytics.Core.Config;
using TitaniumAnalytics.Core.Data;
using TitaniumAnalytics.Core.Engine;
using TitaniumAnalytics.Core.Facts;
using TitaniumAnalytics.Core.Util;
using TitaniumAnalytics.Data;

namespace TitaniumAnalytics.Tests;

/// <summary>
/// The C# engine against results written by the Python app (TestData/python_3000_*.csv, made with
/// make_reference.py from jensen_beach_ahu1_3000.csv): every cell of every row, for all six baseline methods.
/// </summary>
public class EngineParityTests
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    static List<Dictionary<string, string>> ReadCsv(string path)
    {
        var lines = File.ReadAllLines(path);
        var header = lines[0].Split(',');
        return lines.Skip(1).Select(l =>
        {
            var f = l.Split(',');
            var d = new Dictionary<string, string>();
            for (int i = 0; i < header.Length; i++) d[header[i]] = i < f.Length ? f[i] : "";
            return d;
        }).ToList();
    }

    static bool Same(string py, object? cs)
    {
        if (cs is null) return py is "" or "nan" or "inf" or "-inf";
        if (cs is bool b) return py == (b ? "True" : "False");
        if (cs is string s) return py == s;
        double v = Convert.ToDouble(cs, Inv);
        if (!double.TryParse(py, NumberStyles.Float, Inv, out var p)) return false;
        return p == v || Math.Abs(p - v) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(p), Math.Abs(v)));
    }

    static ExtractedSeries Series() => DataLoader.ExtractSeries(DataLoader.ReadTable(Data("jensen_beach_ahu1_3000.csv")), null, "AHU 1 (channel 0) [Fahrenheit]");

    [Theory]
    [InlineData("bollinger")]
    [InlineData("ewma")]
    [InlineData("percentile")]
    [InlineData("iqr")]
    [InlineData("mad")]
    [InlineData("sametime")]
    public void Every_cell_matches_the_Python_engine(string method)
    {
        var s = Series();
        var r = ExtremeChangeEngine.RunCore(s.Timestamps, s.Values, new ExtremeParams { BaselineMethod = method, MaxGapMinutes = 30 },
                                            new ChangeParams(), new MaterialityWeights(), s.GapTimes);
        var py = ReadCsv(Data($"python_3000_{method}.csv"));
        Assert.Equal(py.Count, r.Table.Count);
        var bad = new List<string>();
        for (int i = 0; i < py.Count; i++)
            foreach (var col in AnalysisTable.ColumnOrder)
                if (py[i].TryGetValue(col, out var pv) && !Same(pv, r.Table.Cell(col, i)))
                    bad.Add($"row {i} {col}: py={pv} cs={r.Table.Cell(col, i)}");
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(10)));
    }

    [Fact]
    public void Report_facts_match_the_Python_facts()
    {
        var s = Series();
        var r = ExtremeChangeEngine.RunCore(s.Timestamps, s.Values, new ExtremeParams(), new ChangeParams(), new MaterialityWeights(), s.GapTimes);
        var facts = ResultsFacts.Compute(r.Table, null, "AHU 1", "°F", "x");
        var cs = JsonSerializer.SerializeToNode(facts)!;
        var py = JsonNode.Parse(File.ReadAllText(Data("python_3000_facts.json")))!;
        foreach (var key in new[] { "readings", "interval_minutes", "value_min", "value_max", "value_mean", "deviation_threshold", "sensor_step" })
            Assert.Equal(py[key]!.GetValue<double>(), cs[key]!.GetValue<double>(), 9);
        Assert.Equal(py["abnormalities"]!.AsArray().Count, cs["abnormalities"]!.AsArray().Count);
        Assert.Equal(py["daily_cycle"]!["transition_hours"]!.ToJsonString(), cs["daily_cycle"]!["transition_hours"]!.ToJsonString());
        Assert.Equal(py["engine_flags"]!["events"]!.GetValue<int>(), cs["engine_flags"]!["events"]!.GetValue<int>());
    }

    [Fact]
    public void Max_time_gap_removes_the_reading_after_a_long_gap()
    {
        var s = Series();
        var r = ExtremeChangeEngine.RunCore(s.Timestamps, s.Values, new ExtremeParams(), new ChangeParams(), new MaterialityWeights(), s.GapTimes);
        Assert.Equal(3000, r.Summary.ReadingsInFile);
        Assert.Equal(1, r.Summary.SkippedReadings);
        Assert.Equal(2999, r.Summary.RowCount);
        var off = ExtremeChangeEngine.RunCore(s.Timestamps, s.Values, new ExtremeParams { MaxGapMinutes = 0 }, new ChangeParams(), new MaterialityWeights());
        Assert.Equal("Max time gap is off.", off.Summary.MaxGapNote);
        Assert.Equal(3000, off.Summary.RowCount);
    }
}

/// <summary>The file reader: the sensor-export layout (units row, Date + Time, UTC epoch).</summary>
public class DataLoaderTests
{
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    [Fact]
    public void Sensor_export_layout_is_normalised()
    {
        var df = DataLoader.ReadTable(Data("jensen_beach_ahu1_96.csv"));
        Assert.Equal(new[] { "DateTime", "AHU 1 (channel 0) [Fahrenheit]", "Date", "Time", "Timezone", "Timestamp (UTC)", "Day/Night" },
                     DataLoader.ColumnNames(df).ToArray());
        Assert.Equal(96, df.RowCount);
        Assert.Equal("Timestamp (UTC)", df.EpochColumn);
        Assert.Equal(3, df.SourceRows[0]);                // header = line 1, units row = line 2
        var s = DataLoader.ExtractSeries(df, null, "AHU 1 (channel 0) [Fahrenheit]");
        Assert.Equal("2025-11-01 00:12:44", s.Timestamps.Text(0));
        Assert.Equal(74.1083, s.Values[0]);
        Assert.Equal(new[] { "Day/Night" }, s.Categories.ToArray());
        Assert.NotNull(s.Meta.UtcSeconds);
    }

    [Fact]
    public void Period_outside_the_data_is_an_error()
    {
        var df = DataLoader.ReadTable(Data("jensen_beach_ahu1_96.csv"));
        var ex = Assert.Throws<DataLoadException>(() => DataLoader.ExtractSeries(df, null, "AHU 1 (channel 0) [Fahrenheit]", "2030-01-01", "2030-02-01"));
        Assert.Equal("No readings fall inside the selected time period.", ex.Message);
        Assert.Throws<DataLoadException>(() => DataLoader.ExtractSeries(df, null, "nope"));
    }
}

/// <summary>Python behaviour the port relies on.</summary>
public class PythonCompatibilityTests
{
    [Theory]
    [InlineData(72.095, 2, 72.09)]      // stored as 72.0949999..., Python's round() gives 72.09
    [InlineData(2.675, 2, 2.67)]
    [InlineData(0.125, 2, 0.12)]        // half to even
    [InlineData(-1.005, 2, -1.0)]
    public void RoundPy_rounds_like_Python(double x, int n, double expected) => Assert.Equal(expected, Py.RoundPy(x, n));

    [Theory]
    [InlineData(1.0, "1.0")]
    [InlineData(1e16, "1e+16")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(0.00001, "1e-05")]
    [InlineData(123456789.125, "123456789.125")]
    public void FloatRepr_matches_Python(double x, string expected) => Assert.Equal(expected, Py.FloatRepr(x));

    [Fact]
    public void Quantile_uses_linear_interpolation() => Assert.Equal(2.5, Py.Quantile([1, 2, 3, 4], 0.5));

    [Fact]
    public void Ini_reads_inline_comments_and_later_files_win()
    {
        var ini = new IniSettings(".", "[history]\nserver = .\\SQLEXPRESS   ; as in SSMS\nenabled = true\n[defaults]\nk_e = 2.5\n");
        Assert.Equal(".\\SQLEXPRESS", ini.Get(null, "history", "server"));
        Assert.True(ini.GetBool(null, "history", "enabled", false));
        Assert.Equal(2.5, AnalysisDefaults.From(ini).K_E);
    }
}

/// <summary>The AI guardrail and the history settings.</summary>
public class AiAndHistoryTests
{
    [Fact]
    public void Sentences_with_numbers_not_in_the_facts_are_removed()
    {
        var facts = new JsonObject { ["extreme_readings"] = 412, ["value_max"] = 78.31 };
        var allowed = NumberGuard.Allowed(facts, "");
        Assert.True(NumberGuard.Ok("There were 412 extreme readings, up to 78.31 °F.", allowed));
        Assert.True(NumberGuard.Ok("It peaked at 78.3 on day 3 of 2026.", allowed));      // rounding, small counts, years
        Assert.False(NumberGuard.Ok("About 530 readings were extreme.", allowed));
    }

    sealed class FakeModel(string answer) : IChatModel
    {
        public string ModelName => "fake";
        public Task<string> CompleteAsync(string system, string user, bool jsonObject, CancellationToken ct = default) => Task.FromResult(answer);
    }

    [Fact]
    public async Task Ask_keeps_verified_sentences_only()
    {
        var facts = new JsonObject { ["engine_summary"] = new JsonObject { ["extreme_periods"] = 412 } };
        var a = await new AskAi(new FakeModel("There were 412 extreme readings. That is 37% more than last year.")).AskAsync("How many?", facts);
        Assert.Equal("There were 412 extreme readings.", a["answer"]);
        Assert.Equal(1, a["removed"]);
    }

    [Fact]
    public async Task Without_a_key_a_built_in_answer_is_given()
    {
        var a = await new AskAi(null).AskAsync("How many?", new JsonObject { ["engine_summary"] = new JsonObject { ["extreme_periods"] = 5, ["confirmed_shift_periods"] = 1 } });
        Assert.Equal("built-in", a["source"]);
        Assert.Contains("Extreme readings: 5", (string)a["answer"]!);
    }

    [Fact]
    public void History_connection_string_uses_windows_sign_in()
    {
        var s = HistorySettings.Load(new IniSettings(".", "[history]\nenabled = true\nserver = .\\SQLEXPRESS\ndatabase = PBI_Projects\n"));
        Assert.Empty(s.Missing());
        string cs = s.BuildConnectionString();
        Assert.Contains("Integrated Security=True", cs);
        Assert.Contains("Initial Catalog=PBI_Projects", cs);
        Assert.Equal(("AHU 1 (channel 0)", "Fahrenheit"), HistoryWriter.SplitChannel("AHU 1 (channel 0) [Fahrenheit]"));
    }
}
