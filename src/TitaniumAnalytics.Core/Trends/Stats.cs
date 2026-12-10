using System.Globalization;
using System.Text.Json.Nodes;
using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Trends;

/// <summary>numpy / pandas / Python helpers used by the trends, forecast and health modules.</summary>
public static class Stats
{
    internal static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Python _r: round(float(x), n), or null for NaN / inf.</summary>
    public static double? R(double x, int n = 2) => double.IsFinite(x) ? Py.RoundPy(x, n) : null;
    public static double? R(double? x, int n = 2) => x is { } v ? R(v, n) : null;

    public static JsonNode? J(double? x) => x is { } v ? JsonValue.Create(v) : null;
    public static JsonNode? J(double x, int n) => J(R(x, n));

    /// <summary>Monday = 0 (pandas dayofweek).</summary>
    public static int Dow(DateTime t) => ((int)t.DayOfWeek + 6) % 7;

    /// <summary>pd.Period(..., "M").ordinal: months since January 1970.</summary>
    public static int MonthOrdinal(int year, int month) => (year - 1970) * 12 + month - 1;
    public static (int Y, int M) FromOrdinal(int ord) => (1970 + Math.DivRem(ord, 12, out int r) - (r < 0 ? 1 : 0), ((r % 12) + 12) % 12 + 1);
    public static string MonthLabel(int year, int month) => new DateTime(year, month, 1).ToString("MMM yyyy", Inv);
    public static string MonthKey(int year, int month) => $"{year:0000}-{month:00}";

    /// <summary>np.nanmean (NaN when nothing is finite).</summary>
    public static double NanMean(IEnumerable<double> x) => Py.Mean(x);

    /// <summary>np.nanmedian / Series.median (NaN skipped).</summary>
    public static double NanMedian(IEnumerable<double> x) => Py.Median(x);

    /// <summary>np.quantile (linear) of an array without NaN.</summary>
    public static double Quantile(IEnumerable<double> x, double q) => Py.Quantile(x, q);

    /// <summary>Series.rolling(window, min_periods).median() over values in order, NaN skipped.</summary>
    public static double[] RollingMedian(IReadOnlyList<double> v, int window, int minp)
    {
        var outA = new double[v.Count];
        var buf = new double[window];
        for (int i = 0; i < v.Count; i++)
        {
            int c = 0;
            for (int j = Math.Max(0, i - window + 1); j <= i; j++) if (!double.IsNaN(v[j])) buf[c++] = v[j];
            outA[i] = c >= minp && c > 0 ? Py.MedianInPlace(buf, c) : double.NaN;
        }
        return outA;
    }

    /// <summary>np.interp(x, xp, fp, left=nan, right=nan) for increasing xp.</summary>
    public static double Interp(double x, double[] xp, double[] fp)
    {
        int n = xp.Length;
        if (n == 0 || double.IsNaN(x) || x < xp[0] || x > xp[n - 1]) return double.NaN;
        if (x == xp[n - 1]) return fp[n - 1];
        int lo = 0, hi = n - 1;
        while (hi - lo > 1) { int mid = (lo + hi) >> 1; if (xp[mid] <= x) lo = mid; else hi = mid; }
        int j = lo;
        double slope = (fp[j + 1] - fp[j]) / (xp[j + 1] - xp[j]);
        double r = slope * (x - xp[j]) + fp[j];
        if (double.IsNaN(r))
        {
            r = slope * (x - xp[j + 1]) + fp[j + 1];
            if (double.IsNaN(r) && fp[j] == fp[j + 1]) r = fp[j];
        }
        return r;
    }

    /// <summary>math.erfc (W. J. Cody's rational approximations, double precision).</summary>
    public static double Erfc(double x)
    {
        double ax = Math.Abs(x);
        double result;
        if (ax < 0.5)
        {
            double t = x * x;
            double top = (((0.185777706184603153 * t + 3.16112374387056560) * t + 113.864154151050156) * t + 377.485237685302021) * t + 3209.37758913846947;
            double bot = (((t + 23.6012909523441209) * t + 244.024637934444173) * t + 1282.61652607737228) * t + 2844.23683343917062;
            return 1 - x * top / bot;
        }
        if (ax < 4)
        {
            double top = (((((((2.15311535474403846e-8 * ax + 0.564188496988670089) * ax + 8.88314979438837594) * ax + 66.1191906371416295) * ax
                          + 298.635138197400131) * ax + 881.952221241769090) * ax + 1712.04761263407058) * ax + 2051.07837782607147) * ax + 1230.33935479799725;
            double bot = (((((((ax + 15.7449261107098347) * ax + 117.693950891312499) * ax + 537.181101862009858) * ax + 1621.38957456669019) * ax
                          + 3290.79923573345963) * ax + 4362.61909014324716) * ax + 3439.36767414372164) * ax + 1230.33935480374942;
            result = top / bot;
        }
        else
        {
            double z = 1 / (ax * ax);
            double top = ((((0.0163153871373020978 * z + 0.305326634961232344) * z + 0.360344899949804439) * z + 0.125781726111229246) * z + 0.0160837851487422766) * z + 6.58749161529837803e-4;
            double bot = ((((z + 2.56852019228982242) * z + 1.87295284992346725) * z + 0.527905102951428412) * z + 0.0605183413124413191) * z + 0.00233520497626869185;
            result = (1 / Math.Sqrt(Math.PI) - z * top / bot) / ax;
        }
        // exp(-x^2) computed in two parts for accuracy
        double xs = Math.Truncate(ax * 16) / 16;
        double del = (ax - xs) * (ax + xs);
        result *= Math.Exp(-xs * xs) * Math.Exp(-del);
        return x < 0 ? 2 - result : result;
    }

    /// <summary>f"{v:,.{n}f}" with Python's rounding (exact value, half to even).</summary>
    public static string Fixed(double v, int n, bool thousands = true)
    {
        double r = Py.RoundPy(v, n);
        string s = r.ToString((thousands ? "N" : "F") + n, Inv);
        return s == "-0" || s.StartsWith("-0.") && r == 0 ? s.TrimStart('-') : s;
    }

    /// <summary>f"{v:g}"</summary>
    public static string G(double v) => Py.FormatG(v);

    /// <summary>f"{v:+g}"</summary>
    public static string SignedG(double v) => (v >= 0 ? "+" : "") + Py.FormatG(v);

    /// <summary>Text of a JSON number as Python prints the value (12.0 stays "12.0", 5 stays "5").</summary>
    public static string Str(double? v, bool isInt = false) => v is null ? "None" : isInt ? ((long)v.Value).ToString(Inv) : Py.FloatRepr(v.Value);
}
