using TitaniumAnalytics.Core.Util;

namespace TitaniumAnalytics.Core.Engine;

/// <summary>
/// Rolling-window statistics written the way pandas computes them (pandas/_libs/window/aggregations.pyx):
/// Kahan-compensated add/remove for the mean, Welford add/remove for the variance, the same
/// "all values equal" and sign corrections, and the same min_periods rules. NaN values are skipped.
/// </summary>
public static class Rolling
{
    /// <summary>Fixed window bounds: start = max(0, i + 1 - window), end = i + 1.</summary>
    static (int[] start, int[] end) FixedBounds(int n, int window)
    {
        var s = new int[n];
        var e = new int[n];
        for (int i = 0; i < n; i++) { e[i] = i + 1; s[i] = Math.Max(0, i + 1 - window); }
        return (s, e);
    }

    // ------------------------------------------------------------------ mean
    public static double[] Mean(double[] values, int window, int minPeriods)
    {
        var (start, end) = FixedBounds(values.Length, window);
        return MeanBounds(values, start, end, minPeriods);
    }

    static double[] MeanBounds(double[] values, int[] start, int[] end, int minp)
    {
        int n = start.Length;
        var output = new double[n];
        double sumX = 0, compAdd = 0, compRemove = 0, prevValue = 0;
        long nobs = 0, negCt = 0, numConsecutiveSame = 0;
        for (int i = 0; i < n; i++)
        {
            int s = start[i], e = end[i];
            if (i == 0 || s >= end[i - 1])
            {
                prevValue = values[s];
                numConsecutiveSame = 0;
                sumX = compAdd = compRemove = 0;
                nobs = 0; negCt = 0;
                for (int j = s; j < e; j++)
                    AddMean(values[j], ref nobs, ref sumX, ref negCt, ref compAdd, ref numConsecutiveSame, ref prevValue);
            }
            else
            {
                for (int j = start[i - 1]; j < s; j++)
                    RemoveMean(values[j], ref nobs, ref sumX, ref negCt, ref compRemove);
                for (int j = end[i - 1]; j < e; j++)
                    AddMean(values[j], ref nobs, ref sumX, ref negCt, ref compAdd, ref numConsecutiveSame, ref prevValue);
            }
            output[i] = CalcMean(minp, nobs, negCt, sumX, numConsecutiveSame, prevValue);
        }
        return output;
    }

    static void AddMean(double val, ref long nobs, ref double sumX, ref long negCt, ref double comp,
                        ref long numConsecutiveSame, ref double prevValue)
    {
        if (double.IsNaN(val)) return;
        nobs++;
        double y = val - comp;
        double t = sumX + y;
        comp = t - sumX - y;
        sumX = t;
        if (double.IsNegative(val)) negCt++;
        if (val == prevValue) numConsecutiveSame++; else numConsecutiveSame = 1;
        prevValue = val;
    }

    static void RemoveMean(double val, ref long nobs, ref double sumX, ref long negCt, ref double comp)
    {
        if (double.IsNaN(val)) return;
        nobs--;
        double y = -val - comp;
        double t = sumX + y;
        comp = t - sumX - y;
        sumX = t;
        if (double.IsNegative(val)) negCt--;
    }

    static double CalcMean(long minp, long nobs, long negCt, double sumX, long numConsecutiveSame, double prevValue)
    {
        if (nobs >= minp && nobs > 0)
        {
            double result = sumX / nobs;
            if (numConsecutiveSame >= nobs) result = prevValue;
            else if (negCt == 0 && result < 0) result = 0;
            else if (negCt == nobs && result > 0) result = 0;
            return result;
        }
        return double.NaN;
    }

    // ------------------------------------------------------------------ variance / std
    public static double[] Std(double[] values, int window, int minPeriods, int ddof = 1)
    {
        var v = Var(values, window, minPeriods, ddof);
        for (int i = 0; i < v.Length; i++) v[i] = Math.Sqrt(v[i]);
        return v;
    }

    public static double[] Var(double[] values, int window, int minPeriods, int ddof = 1)
    {
        var (start, end) = FixedBounds(values.Length, window);
        int n = values.Length;
        var output = new double[n];
        double meanX = 0, ssqdmX = 0, compAdd = 0, compRemove = 0, prevValue = 0;
        long nobs = 0, numConsecutiveSame = 0;
        for (int i = 0; i < n; i++)
        {
            int s = start[i], e = end[i];
            if (i == 0 || s >= end[i - 1])
            {
                prevValue = values[s];
                numConsecutiveSame = 0;
                meanX = ssqdmX = 0; nobs = 0; compAdd = compRemove = 0;
                for (int j = s; j < e; j++)
                    AddVar(values[j], ref nobs, ref meanX, ref ssqdmX, ref compAdd, ref numConsecutiveSame, ref prevValue);
            }
            else
            {
                for (int j = start[i - 1]; j < s; j++)
                    RemoveVar(values[j], ref nobs, ref meanX, ref ssqdmX, ref compRemove);
                for (int j = end[i - 1]; j < e; j++)
                    AddVar(values[j], ref nobs, ref meanX, ref ssqdmX, ref compAdd, ref numConsecutiveSame, ref prevValue);
            }
            output[i] = CalcVar(minPeriods, ddof, nobs, ssqdmX, numConsecutiveSame);
        }
        return output;
    }

    static void AddVar(double val, ref long nobs, ref double meanX, ref double ssqdmX, ref double comp,
                       ref long numConsecutiveSame, ref double prevValue)
    {
        if (double.IsNaN(val)) return;
        if (val == prevValue) numConsecutiveSame++; else numConsecutiveSame = 1;
        prevValue = val;
        nobs++;
        double prevMean = meanX - comp;
        double y = val - comp;
        double t = y - meanX;
        comp = t + meanX - y;
        double delta = t;
        if (nobs != 0) meanX += delta / nobs; else meanX = 0;
        ssqdmX += (val - prevMean) * (val - meanX);
    }

    static void RemoveVar(double val, ref long nobs, ref double meanX, ref double ssqdmX, ref double comp)
    {
        if (double.IsNaN(val)) return;
        nobs--;
        if (nobs != 0)
        {
            double prevMean = meanX - comp;
            double y = val - comp;
            double t = y - meanX;
            comp = t + meanX - y;
            double delta = t;
            meanX -= delta / nobs;
            ssqdmX -= (val - prevMean) * (val - meanX);
        }
        else
        {
            meanX = 0; ssqdmX = 0;
        }
    }

    static double CalcVar(long minp, int ddof, long nobs, double ssqdmX, long numConsecutiveSame)
    {
        if (nobs >= minp && nobs > ddof)
        {
            if (numConsecutiveSame >= nobs || nobs == 1) return 0;
            double result = ssqdmX / (nobs - ddof);
            if (result < 0) result = 0;
            return result;
        }
        return double.NaN;
    }

    // ------------------------------------------------------------------ sum (counts of flags)
    public static double[] Sum(double[] values, int window, int minPeriods)
    {
        int n = values.Length;
        var output = new double[n];
        for (int i = 0; i < n; i++)
        {
            int s = Math.Max(0, i + 1 - window);
            double sum = 0, c = 0; long nobs = 0;
            for (int j = s; j <= i; j++)
            {
                double v = values[j];
                if (double.IsNaN(v)) continue;
                nobs++;
                double y = v - c, t = sum + y;
                c = t - sum - y; sum = t;
            }
            output[i] = nobs >= minPeriods && nobs > 0 ? sum : double.NaN;
        }
        return output;
    }

    // ------------------------------------------------------------------ medians
    /// <summary>x.expanding(min_periods).median()</summary>
    public static double[] ExpandingMedian(double[] values, int minPeriods)
    {
        int n = values.Length;
        var output = new double[n];
        var sorted = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            double v = values[i];
            if (!double.IsNaN(v))
            {
                int pos = sorted.BinarySearch(v);
                if (pos < 0) pos = ~pos;
                sorted.Insert(pos, v);
            }
            int k = sorted.Count;
            if (k >= minPeriods && k > 0)
                output[i] = k % 2 == 1 ? sorted[k / 2] : (sorted[k / 2 - 1] + sorted[k / 2]) / 2.0;
            else output[i] = double.NaN;
        }
        return output;
    }

    /// <summary>series.rolling(window, min_periods).apply(median absolute deviation, raw=True)</summary>
    public static double[] Mad(double[] values, int window, int minPeriods)
    {
        int n = values.Length;
        var output = new double[n];
        var buf = new double[Math.Max(window, 1)];
        var dev = new double[Math.Max(window, 1)];
        for (int i = 0; i < n; i++)
        {
            int s = Math.Max(0, i + 1 - window);
            int len = i + 1 - s;
            int nobs = 0;
            for (int j = s; j <= i; j++) if (!double.IsNaN(values[j])) nobs++;
            if (nobs < minPeriods) { output[i] = double.NaN; continue; }
            // raw window (np.median of an array with NaN gives NaN, as numpy does)
            bool hasNan = nobs != len;
            if (hasNan) { output[i] = double.NaN; continue; }
            Array.Copy(values, s, buf, 0, len);
            double med = Py.MedianInPlace(buf, len);
            for (int j = 0; j < len; j++) dev[j] = Math.Abs(values[s + j] - med);
            output[i] = Py.MedianInPlace(dev, len);
        }
        return output;
    }

    /// <summary>
    /// Time-based rolling median (pandas rolling("7D") on a sorted DatetimeIndex): the window of
    /// row i holds rows j &lt;= i with t[j] &gt; t[i] - span; at least minPeriods finite values.
    /// </summary>
    public static double[] TimeWindowMedian(long[] ticks, double[] values, long spanTicks, int minPeriods)
    {
        int n = values.Length;
        var output = new double[n];
        var window = new List<double>();
        int start = 0;
        // keep a sorted list of the finite values in [start, i]
        for (int i = 0; i < n; i++)
        {
            if (!double.IsNaN(values[i])) Insert(window, values[i]);
            long lower = ticks[i] - spanTicks;
            while (start < i && ticks[start] <= lower)
            {
                if (!double.IsNaN(values[start])) Remove(window, values[start]);
                start++;
            }
            int k = window.Count;
            output[i] = k >= minPeriods && k > 0
                ? (k % 2 == 1 ? window[k / 2] : (window[k / 2 - 1] + window[k / 2]) / 2.0)
                : double.NaN;
        }
        return output;

        static void Insert(List<double> l, double v)
        {
            int p = l.BinarySearch(v);
            l.Insert(p < 0 ? ~p : p, v);
        }
        static void Remove(List<double> l, double v)
        {
            int p = l.BinarySearch(v);
            if (p >= 0) l.RemoveAt(p);
        }
    }

    // ------------------------------------------------------------------ EWMA
    /// <summary>x.ewm(alpha, adjust=False).mean() (min_periods 0, ignore_na False).</summary>
    public static double[] EwmMean(double[] vals, double alpha)
    {
        int n = vals.Length;
        var output = new double[n];
        if (n == 0) return output;
        double oldWtFactor = 1 - alpha, newWt = alpha;
        double weighted = vals[0];
        long nobs = double.IsNaN(weighted) ? 0 : 1;
        output[0] = nobs >= 1 ? weighted : double.NaN;   // minp = max(min_periods, 1)
        double oldWt = 1;
        for (int i = 1; i < n; i++)
        {
            double cur = vals[i];
            bool isObs = !double.IsNaN(cur);
            if (isObs) nobs++;
            if (!double.IsNaN(weighted))
            {
                oldWt *= oldWtFactor;               // is_observation or not ignore_na
                if (isObs)
                {
                    if (weighted != cur)
                    {
                        weighted = oldWt * weighted + newWt * cur;
                        weighted /= oldWt + newWt;
                    }
                    oldWt = 1;                       // adjust=False
                }
            }
            else if (isObs)
            {
                weighted = cur;
            }
            output[i] = nobs >= 1 ? weighted : double.NaN;
        }
        return output;
    }
}
