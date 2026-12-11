using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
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

    static SqlServerConnectionFactory() => Sql.Bulk = BulkAsync;

    /// <summary>Clustered primary keys of the tables the app bulk-loads (database\tables\titanium_analytics_history.sql).</summary>
    static readonly Dictionary<string, string[]> ClusteredKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stg.AnalysisResult"] = ["ResultFileId", "SourceRowNumber"],
        ["stg.RawReading"] = ["SourceFileId", "SourceRowNumber"],
        ["ta.TimeGap"] = ["AnalysisRunId", "GapNumber"],
    };

    /// <summary>
    /// Many rows into a staging table in one stream (SqlBulkCopy), inside the caller's transaction -
    /// what pyodbc fast_executemany does for the Python app. INSERT ... VALUES batches were far too slow.
    /// </summary>
    static async Task<bool> BulkAsync(DbConnection cn, DbTransaction? tx, string table, IReadOnlyList<string> columns,
                                      IReadOnlyList<object?[]> rows)
    {
        if (cn is not SqlConnection sc || (tx is not null && tx is not SqlTransaction)) return false;
        var names = columns.Select(c => c.Trim('[', ']')).ToList();
        // Rows go in the order of the table's clustered key, and SQL Server is told so (order hints): without that it
        // sorts the rows first and waits for memory to do it (RESOURCE_SEMAPHORE) - on a busy or small server for minutes.
        var keys = (ClusteredKeys.TryGetValue(table, out var k) ? k : []).Select(c => names.IndexOf(c)).ToList();
        if (keys.Count == 0 || keys.Any(i => i < 0)) keys.Clear();
        else rows = rows.OrderBy(r => Convert.ToInt64(r[keys[0]], CultureInfo.InvariantCulture))
                        .ThenBy(r => keys.Count > 1 ? Convert.ToInt64(r[keys[1]], CultureInfo.InvariantCulture) : 0).ToList();
        var dt = new DataTable();
        for (int c = 0; c < names.Count; c++)
        {
            // one type per column: the values' own type when they all agree, else text
            Type? type = null;
            bool mixed = false;
            foreach (var r in rows)
            {
                var v = r[c];
                if (v is null || v is DBNull) continue;
                var t = v.GetType();
                if (type is null) type = t;
                else if (type != t) { mixed = true; break; }
            }
            dt.Columns.Add(names[c], mixed || type is null ? typeof(string) : type);
        }
        var textCols = Enumerable.Range(0, names.Count).Where(c => dt.Columns[c].DataType == typeof(string)).ToHashSet();
        dt.BeginLoadData();
        foreach (var r in rows)
        {
            var vals = new object[names.Count];
            for (int c = 0; c < names.Count; c++)
            {
                var v = r[c];
                vals[c] = v is null ? DBNull.Value
                    : v is double d && !double.IsFinite(d) ? DBNull.Value
                    : textCols.Contains(c) && v is not string ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? (object)DBNull.Value
                    : v;
            }
            dt.Rows.Add(vals);
        }
        dt.EndLoadData();
        using var bulk = new SqlBulkCopy(sc, SqlBulkCopyOptions.Default, (SqlTransaction?)tx)
        {
            DestinationTableName = table,
            BulkCopyTimeout = 600,
            BatchSize = 5000,
        };
        foreach (var n in names) bulk.ColumnMappings.Add(n, n);
        foreach (int i in keys) bulk.ColumnOrderHints.Add(names[i], SortOrder.Ascending);
        await bulk.WriteToServerAsync(dt);
        return true;
    }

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
