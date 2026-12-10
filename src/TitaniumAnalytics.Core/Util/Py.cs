using System.Globalization;
using System.Text;

namespace TitaniumAnalytics.Core.Util;

/// <summary>
/// Small helpers that reproduce the Python / numpy / pandas behaviour the original app relies on
/// (rounding, text of values, medians and quantiles), so the C# results match the Python ones.
/// </summary>
public static class Py
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ rounding
    /// <summary>numpy.round / pandas Series.round: rint(x * 10^d) / 10^d (round half to even).</summary>
    public static double Round(double x, int digits)
    {
        if (double.IsNaN(x) || double.IsInfinity(x)) return x;
        if (digits >= 0)
        {
            double f = Math.Pow(10, digits);
            return Math.Round(x * f, MidpointRounding.ToEven) / f;
        }
        double g = Math.Pow(10, -digits);
        return Math.Round(x / g, MidpointRounding.ToEven) * g;
    }

    /// <summary>
    /// Python's built-in round(x, digits) for a float: rounds the exact binary value (round(72.095, 2) is
    /// 72.09 because 72.095 is stored as 72.0949999...), unlike numpy's x * 100 shortcut.
    /// </summary>
    public static double RoundPy(double x, int digits)
    {
        if (!double.IsFinite(x) || x == 0) return x;
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long mant = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp++; else mant |= 1L << 52;
        exp -= 1075;                                   // x = mant * 2^exp
        if (exp >= 0 || digits > 300) return x;        // already an integer (or no rounding possible)
        var pow10 = System.Numerics.BigInteger.Pow(10, Math.Abs(digits));
        System.Numerics.BigInteger num = mant, den = System.Numerics.BigInteger.One << -exp;
        if (digits >= 0) num *= pow10; else den *= pow10;
        var q = System.Numerics.BigInteger.DivRem(num, den, out var rem);
        int cmp = (rem * 2).CompareTo(den);
        if (cmp > 0 || (cmp == 0 && !q.IsEven)) q += 1;
        double result = digits >= 0 ? (double)q / Math.Pow(10, digits) : (double)(q * pow10);
        if (digits >= 0 && digits > 22) result = double.Parse(q.ToString() + "E-" + digits, CultureInfo.InvariantCulture);
        return neg ? -result : result;
    }

    /// <summary>Python's built-in round(x) -> int (half to even).</summary>
    public static long RoundInt(double x) => (long)Math.Round(x, MidpointRounding.ToEven);

    // ------------------------------------------------------------------ statistics
    /// <summary>numpy.median of the finite values (NaN when empty).</summary>
    public static double Median(IEnumerable<double> values)
    {
        var a = values.Where(v => !double.IsNaN(v)).ToArray();
        return MedianInPlace(a, a.Length);
    }

    /// <summary>Median of the first n entries of a (a is sorted in place).</summary>
    public static double MedianInPlace(double[] a, int n)
    {
        if (n == 0) return double.NaN;
        Array.Sort(a, 0, n);
        int h = n / 2;
        return n % 2 == 1 ? a[h] : (a[h - 1] + a[h]) / 2.0;
    }

    /// <summary>pandas Series.quantile / numpy.percentile with linear interpolation (NaN skipped).</summary>
    public static double Quantile(IEnumerable<double> values, double q)
    {
        var a = values.Where(v => !double.IsNaN(v)).ToArray();
        if (a.Length == 0) return double.NaN;
        Array.Sort(a);
        return QuantileSorted(a, q);
    }

    public static double QuantileSorted(double[] a, double q)
    {
        int n = a.Length;
        if (n == 0) return double.NaN;
        double idx = (n - 1) * q;
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(lo + 1, n - 1);
        double t = idx - lo;
        return Lerp(a[lo], a[hi], t);
    }

    /// <summary>numpy's _lerp (stable at both ends).</summary>
    public static double Lerp(double a, double b, double t)
    {
        double diff = b - a;
        double r = a + diff * t;
        if (t >= 0.5) r = b - diff * (1 - t);
        if (a == b) r = a;
        return r;
    }

    public static double Mean(IEnumerable<double> values)
    {
        // pandas nanmean: plain sum / count of the finite values (numpy pairwise sum)
        var a = values.Where(v => !double.IsNaN(v)).ToArray();
        return a.Length == 0 ? double.NaN : PairwiseSum(a, 0, a.Length) / a.Length;
    }

    /// <summary>Sample standard deviation (ddof=1) of the non-NaN values, as pandas Series.std().</summary>
    public static double Std(IEnumerable<double> values, int ddof = 1)
    {
        var a = values.Where(v => !double.IsNaN(v)).ToArray();
        int n = a.Length;
        if (n - ddof <= 0) return double.NaN;
        double m = PairwiseSum(a, 0, n) / n;
        var sq = new double[n];
        for (int i = 0; i < n; i++) { double d = a[i] - m; sq[i] = d * d; }
        return Math.Sqrt(PairwiseSum(sq, 0, n) / (n - ddof));
    }

    /// <summary>numpy's pairwise summation (blocks of 8, recursion above 128 items).</summary>
    public static double PairwiseSum(double[] a, int start, int n)
    {
        if (n < 8)
        {
            double s = 0;  // numpy starts from -0.0 so an empty / all -0.0 sum stays -0.0; irrelevant here
            for (int i = 0; i < n; i++) s += a[start + i];
            return s;
        }
        if (n <= 128)
        {
            double r0 = a[start], r1 = a[start + 1], r2 = a[start + 2], r3 = a[start + 3],
                   r4 = a[start + 4], r5 = a[start + 5], r6 = a[start + 6], r7 = a[start + 7];
            int i;
            for (i = 8; i < n - n % 8; i += 8)
            {
                r0 += a[start + i]; r1 += a[start + i + 1]; r2 += a[start + i + 2]; r3 += a[start + i + 3];
                r4 += a[start + i + 4]; r5 += a[start + i + 5]; r6 += a[start + i + 6]; r7 += a[start + i + 7];
            }
            double res = ((r0 + r1) + (r2 + r3)) + ((r4 + r5) + (r6 + r7));
            for (; i < n; i++) res += a[start + i];
            return res;
        }
        int n2 = n / 2;
        n2 -= n2 % 8;
        return PairwiseSum(a, start, n2) + PairwiseSum(a, start + n2, n - n2);
    }

    // ------------------------------------------------------------------ text of values
    /// <summary>Python repr()/str() of a float: shortest round-trip digits, Python's notation rules.</summary>
    public static string FloatRepr(double d)
    {
        if (double.IsNaN(d)) return "nan";
        if (double.IsPositiveInfinity(d)) return "inf";
        if (double.IsNegativeInfinity(d)) return "-inf";
        if (d == 0) return (1 / d) < 0 ? "-0.0" : "0.0";
        string r = d.ToString("E16", Inv);           // to find the exponent
        string shortest = d.ToString("R", Inv);
        // digits and exponent of the shortest form
        bool neg = shortest.StartsWith('-');
        string s = neg ? shortest[1..] : shortest;
        int exp;
        string digits;
        int ePos = s.IndexOfAny(['E', 'e']);
        string mant = ePos >= 0 ? s[..ePos] : s;
        int exp10 = ePos >= 0 ? int.Parse(s[(ePos + 1)..], Inv) : 0;
        int dot = mant.IndexOf('.');
        string intPart = dot >= 0 ? mant[..dot] : mant;
        string frac = dot >= 0 ? mant[(dot + 1)..] : "";
        digits = (intPart + frac).TrimStart('0');
        int leadingZeros = (intPart + frac).Length - (intPart + frac).TrimStart('0').Length;
        exp = intPart.Length - 1 + exp10 - leadingZeros;   // decimal exponent of the first digit
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) digits = "0";
        _ = r;
        var sb = new StringBuilder();
        if (neg) sb.Append('-');
        if (exp < -4 || exp >= 16)
        {
            sb.Append(digits[0]);
            if (digits.Length > 1) sb.Append('.').Append(digits, 1, digits.Length - 1);
            sb.Append('e').Append(exp < 0 ? '-' : '+').Append(Math.Abs(exp).ToString("00", Inv));
        }
        else if (exp < 0)
        {
            sb.Append("0.").Append('0', -exp - 1).Append(digits);
        }
        else if (digits.Length <= exp + 1)
        {
            sb.Append(digits).Append('0', exp + 1 - digits.Length).Append(".0");
        }
        else
        {
            sb.Append(digits, 0, exp + 1).Append('.').Append(digits, exp + 1, digits.Length - exp - 1);
        }
        return sb.ToString();
    }

    /// <summary>Python's format(x, "g"): 6 significant digits, trailing zeros removed.</summary>
    public static string FormatG(double x)
    {
        if (double.IsNaN(x)) return "nan";
        if (double.IsInfinity(x)) return x > 0 ? "inf" : "-inf";
        if (x == 0) return "0";
        string e = x.ToString("E5", Inv);            // d.ddddddE+xxx
        int exp = int.Parse(e[(e.IndexOf('E') + 1)..], Inv);
        if (exp < -4 || exp >= 6)
        {
            string m = e[..e.IndexOf('E')].TrimEnd('0').TrimEnd('.');
            return m + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00", Inv);
        }
        string f = x.ToString("F" + Math.Max(0, 5 - exp), Inv);
        if (f.Contains('.')) f = f.TrimEnd('0').TrimEnd('.');
        return f;
    }

    /// <summary>str(pd.Timestamp): "YYYY-MM-DD HH:MM:SS" (+ fraction when there is one).</summary>
    public static string TimestampStr(DateTime t)
    {
        string s = t.ToString("yyyy-MM-dd HH:mm:ss", Inv);
        long frac = t.Ticks % TimeSpan.TicksPerSecond;   // 100 ns units
        if (frac == 0) return s;
        if (frac % 10 == 0) return s + "." + (frac / 10).ToString("000000", Inv);
        return s + "." + (frac * 100).ToString("000000000", Inv);
    }

    /// <summary>str(datetime.time).</summary>
    public static string TimeStr(TimeOnly t)
    {
        string s = t.ToString("HH:mm:ss", Inv);
        long frac = t.Ticks % TimeSpan.TicksPerSecond;
        return frac == 0 ? s : s + "." + (frac / 10).ToString("000000", Inv);
    }

    /// <summary>Python str(v) of a cell value (what pandas .astype(str) gives).</summary>
    public static string Str(object? v) => v switch
    {
        null => "nan",
        string s => s,
        double d => FloatRepr(d),
        float f => FloatRepr(f),
        long l => l.ToString(Inv),
        int i => i.ToString(Inv),
        bool b => b ? "True" : "False",
        DateTime t => TimestampStr(t),
        TimeOnly t => TimeStr(t),
        _ => Convert.ToString(v, Inv) ?? "",
    };

    /// <summary>"".join(ch for ch in str(name).lower() if ch.isalnum())</summary>
    public static string Norm(string? name)
    {
        var sb = new StringBuilder();
        foreach (char ch in (name ?? "").ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    public static bool IsBlank(object? v) => v is null || (v is double d && double.IsNaN(d));

    /// <summary>Python float(text): optional spaces, sign, digits, '.', exponent, nan/inf, '_' separators.</summary>
    public static bool TryParseFloat(string? text, out double value)
    {
        value = double.NaN;
        if (text is null) return false;
        string s = text.Trim();
        if (s.Length == 0) return false;
        string low = s.ToLowerInvariant().TrimStart('+', '-');
        if (low is "nan" or "inf" or "infinity")
        {
            bool negative = s.StartsWith('-');
            value = low == "nan" ? double.NaN : negative ? double.NegativeInfinity : double.PositiveInfinity;
            return true;
        }
        if (s.Contains('_'))
        {
            if (s.StartsWith('_') || s.EndsWith('_') || s.Contains("__")) return false;
            s = s.Replace("_", "");
        }
        foreach (char c in s)
            if (!(char.IsAsciiDigit(c) || c is '.' or 'e' or 'E' or '+' or '-')) return false;
        return double.TryParse(s, NumberStyles.Float, Inv, out value);
    }

    /// <summary>pd.to_numeric(..., errors="coerce") of one value.</summary>
    public static double ToNumber(object? v) => v switch
    {
        null => double.NaN,
        double d => d,
        long l => l,
        int i => i,
        float f => f,
        bool b => b ? 1 : 0,
        string s => TryParseFloat(s, out var x) ? x : double.NaN,
        _ => double.NaN,
    };
}
