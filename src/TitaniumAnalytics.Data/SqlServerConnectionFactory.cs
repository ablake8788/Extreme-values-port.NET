using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace TitaniumAnalytics.Data;

/// <summary>SQL Server connections through Microsoft.Data.SqlClient.</summary>
public sealed class SqlServerConnectionFactory : IHistoryConnectionFactory
{
    public DbConnection Create(HistorySettings settings)
    {
        var missing = settings.Missing();
        if (missing.Count > 0)
            throw new HistoryDbException("History database is not configured: add " + string.Join(", ", missing) + " to config.local.ini.");
        return new SqlConnection(settings.BuildConnectionString());
    }
}
