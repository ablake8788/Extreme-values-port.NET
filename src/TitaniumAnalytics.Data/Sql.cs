using System.Data;
using System.Data.Common;

namespace TitaniumAnalytics.Data;

/// <summary>
/// Small ADO.NET helpers. SQL is written with '?' placeholders like the Python (pyodbc) code;
/// they become @p0, @p1 ... parameters, so every value is sent as a parameter, never pasted into SQL.
/// </summary>
public static class Sql
{
    static string Bind(DbCommand cmd, string sql, object?[] args)
    {
        var sb = new System.Text.StringBuilder(sql.Length + 16);
        int k = 0;
        bool inString = false;
        foreach (char c in sql)
        {
            if (c == '\'') inString = !inString;
            if (c == '?' && !inString)
            {
                string name = "@p" + k;
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                object? v = k < args.Length ? args[k] : null;
                p.Value = v switch
                {
                    null => DBNull.Value,
                    double d when !double.IsFinite(d) => DBNull.Value,
                    DateTime dt => dt,
                    _ => v,
                };
                if (v is byte[]) p.DbType = DbType.Binary;
                if (v is string s && s.Length > 4000) p.Size = -1;
                cmd.Parameters.Add(p);
                sb.Append(name);
                k++;
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    public static DbCommand Command(DbConnection cn, DbTransaction? tx, string sql, params object?[] args)
    {
        var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = Bind(cmd, sql, args);
        cmd.CommandTimeout = 300;
        return cmd;
    }

    public static async Task<int> ExecAsync(DbConnection cn, DbTransaction? tx, string sql, params object?[] args)
    {
        await using var cmd = Command(cn, tx, sql, args);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<object?> ScalarAsync(DbConnection cn, DbTransaction? tx, string sql, params object?[] args)
    {
        await using var cmd = Command(cn, tx, sql, args);
        var v = await cmd.ExecuteScalarAsync();
        return v is DBNull ? null : v;
    }

    public static async Task<List<Dictionary<string, object?>>> QueryAsync(DbConnection cn, DbTransaction? tx, string sql, params object?[] args)
    {
        await using var cmd = Command(cn, tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await r.ReadAsync())
        {
            var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < r.FieldCount; i++) d[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            rows.Add(d);
        }
        return rows;
    }

    /// <summary>
    /// Bulk insert as multi-row INSERT statements (SQL Server allows 2100 parameters and 1000 rows per statement).
    /// </summary>
    /// <summary>
    /// Bulk load for the database in use (SQL Server: SqlBulkCopy, set by SqlServerConnectionFactory).
    /// Returns false when it cannot handle this connection; then the rows go in as INSERT ... VALUES batches.
    /// Python does the same with pyodbc fast_executemany.
    /// </summary>
    public static Func<DbConnection, DbTransaction?, string, IReadOnlyList<string>, IReadOnlyList<object?[]>, Task<bool>>? Bulk { get; set; }

    public static async Task InsertManyAsync(DbConnection cn, DbTransaction? tx, string table, IReadOnlyList<string> columns,
                                             IReadOnlyList<object?[]> rows)
    {
        if (rows.Count == 0) return;
        if (Bulk is { } bulk && await bulk(cn, tx, table, columns, rows)) return;
        int perRow = columns.Count;
        int batch = Math.Max(1, Math.Min(1000, 2000 / perRow));
        string head = $"INSERT INTO {table} ({string.Join(", ", columns.Select(c => c.StartsWith('[') ? c : $"[{c}]"))}) VALUES ";
        string one = "(" + string.Join(", ", Enumerable.Repeat("?", perRow)) + ")";
        for (int i = 0; i < rows.Count; i += batch)
        {
            int n = Math.Min(batch, rows.Count - i);
            var args = new object?[n * perRow];
            for (int r = 0; r < n; r++) Array.Copy(rows[i + r], 0, args, r * perRow, perRow);
            string sql = head + string.Join(", ", Enumerable.Repeat(one, n));
            await ExecAsync(cn, tx, sql, args);
        }
    }
}
