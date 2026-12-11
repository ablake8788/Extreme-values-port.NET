using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace TitaniumAnalytics.Data;

/// <summary>SQL Server connections through Microsoft.Data.SqlClient.</summary>
/// <remarks>
/// A SQL Server on this PC (server = localhost, ".", "(local)" or the PC name) often has TCP/IP and Named Pipes
/// switched off and only Shared Memory on - the Python app reaches it through ODBC, which uses Shared Memory by
/// itself. SqlClient tries TCP and Named Pipes first, so for a local server that cannot be reached that way it
/// also tries Shared Memory ("lpc:") and remembers which one worked.
/// </remarks>
public sealed class SqlServerConnectionFactory : IHistoryConnectionFactory
{
    static readonly ConcurrentDictionary<string, string> Working = new();

    public DbConnection Create(HistorySettings settings)
    {
        var missing = settings.Missing();
        if (missing.Count > 0)
            throw new HistoryDbException("History database is not configured: add " + string.Join(", ", missing) + " to config.local.ini.");
        string cs = settings.BuildConnectionString();
        if (Working.TryGetValue(cs, out var known)) return new SqlConnection(known);
        var b = new SqlConnectionStringBuilder(cs);
        if (!IsLocal(b.DataSource)) return new SqlConnection(cs);
        foreach (var candidate in Candidates(b))
        {
            try
            {
                using var probe = new SqlConnection(candidate);
                probe.Open();
                Working[cs] = candidate;
                return new SqlConnection(candidate);
            }
            catch (SqlException) { /* try the next way in */ }
        }
        return new SqlConnection(cs);      // the caller reports the original error
    }

    static IEnumerable<string> Candidates(SqlConnectionStringBuilder b)
    {
        string original = b.ConnectionString;
        yield return original;
        var (_, instance) = Split(b.DataSource);
        foreach (var src in new[] { "lpc:" + Local(".", instance), "np:" + Local(".", instance), "tcp:" + Local("127.0.0.1", instance) })
        {
            var c = new SqlConnectionStringBuilder(original) { DataSource = src };
            yield return c.ConnectionString;
        }
    }

    static string Local(string host, string instance) => instance.Length > 0 ? $@"{host}\{instance}" : host;

    static (string Host, string Instance) Split(string dataSource)
    {
        var s = dataSource.Trim();
        int colon = s.IndexOf(':');
        if (colon > 0 && colon < 4) s = s[(colon + 1)..];       // tcp: / np: / lpc:
        int comma = s.IndexOf(',');
        if (comma >= 0) s = s[..comma];                          // ,port
        int slash = s.IndexOf('\\');
        return slash >= 0 ? (s[..slash], s[(slash + 1)..]) : (s, "");
    }

    /// <summary>A server on this PC.</summary>
    public static bool IsLocal(string dataSource)
    {
        var (host, _) = Split(dataSource);
        host = host.Trim().ToLowerInvariant();
        return host is "localhost" or "." or "(local)" or "127.0.0.1" or "::1" || host == Environment.MachineName.ToLowerInvariant();
    }
}
