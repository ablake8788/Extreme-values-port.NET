using System.Globalization;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core;

/// <summary>
/// Reads date / time text the way pandas.to_datetime does for the files this app gets
/// (month-first US dates, ISO dates, Excel-style date + time). Time zone suffixes are dropped
/// after converting to the wall time they state (as tz_localize(None) keeps the wall time).
/// </summary>
public static class DateParser
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static readonly string[] Formats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd H:mm", "yyyy-MM-dd H:mm:ss",
        "yyyy/MM/dd", "yyyy/M/d", "yyyy/MM/dd HH:mm:ss", "yyyy/M/d H:mm:ss", "yyyy/M/d H:mm",
        "M/d/yyyy", "M/d/yyyy H:mm", "M/d/yyyy H:mm:ss", "M/d/yyyy h:mm tt", "M/d/yyyy h:mm:ss tt",
        "M/d/yy", "M/d/yy H:mm", "M/d/yy H:mm:ss",
        "M-d-yyyy", "M-d-yyyy H:mm:ss", "M.d.yyyy",
        "d-MMM-yyyy", "d MMM yyyy", "MMM d yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d MMMM yyyy",
        "yyyyMMdd", "yyyyMMdd HHmmss",
    ];

    /// <summary>pd.Timestamp(text) / pd.to_datetime(text): true when the text is a date or a time of day.</summary>
    public static bool TryParse(string? text, out DateTime value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.Length < 4 && !s.Contains(':')) return false;      // "12", "Day" are not dates
        if (DateTime.TryParseExact(s, Formats, Inv, DateTimeStyles.AllowWhiteSpaces, out value)) return true;
        if (TimeOnly.TryParseExact(s, ["H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF", "h:mm tt", "h:mm:ss tt"], Inv,
                                   DateTimeStyles.AllowWhiteSpaces, out var tod))
        {
            value = DateTime.Today.Add(tod.ToTimeSpan());       // dateutil: today's date at that time
            return true;
        }
        if (DateTimeOffset.TryParse(s, Inv, DateTimeStyles.AllowWhiteSpaces, out var dto)
            && (s.EndsWith('Z') || s.Contains('+') || s.LastIndexOf('-') > 7))
        {
            value = dto.DateTime;                                 // wall time as written
            return true;
        }
        return s.Any(char.IsDigit) && DateTime.TryParse(s, Inv, DateTimeStyles.AllowWhiteSpaces, out value);
    }

    /// <summary>pd.to_datetime of one cell value (errors="coerce").</summary>
    public static DateTime? ToDateTime(object? v) => v switch
    {
        null => null,
        DateTime t => t,
        TimeOnly t => DateTime.Today.Add(t.ToTimeSpan()),
        string s => TryParse(s, out var d) ? d : null,
        double d when double.IsNaN(d) => null,
        // pandas treats plain numbers as nanoseconds since 1970
        double d => DateTime.UnixEpoch.AddTicks((long)(d / 100)),
        long l => DateTime.UnixEpoch.AddTicks(l / 100),
        _ => null,
    };

    /// <summary>pd.to_timedelta of a time-of-day text ("11:29:27", "0 days 01:00:00", "1h").</summary>
    public static TimeSpan? ParseTimedelta(string text)
    {
        string s = text.Trim();
        if (TimeSpan.TryParseExact(s, ["h\\:mm\\:ss", "hh\\:mm\\:ss", "h\\:mm\\:ss\\.FFFFFFF", "hh\\:mm\\:ss\\.FFFFFFF"], Inv, out var ts))
            return ts;
        if (s.Contains("days") || s.Contains("day"))
        {
            var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && int.TryParse(parts[0], out int d) && TimeSpan.TryParse(parts[2], Inv, out var rest))
                return TimeSpan.FromDays(d) + rest;
        }
        return null;
    }

    public static string Iso(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss", Inv);
    public static string Text(DateTime t) => Py.TimestampStr(t);
}
