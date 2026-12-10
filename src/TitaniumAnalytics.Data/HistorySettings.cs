using System.Data.Common;
using TitaniumAnalytics.Core.Config;

namespace TitaniumAnalytics.Data;

/// <summary>A message that is safe to show (no passwords).</summary>
public sealed class HistoryDbException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// [history] settings (Python: history_db.HistorySettings), same keys and environment variables:
/// TAL_HISTORY_ENABLED, TAL_HISTORY_SERVER, TAL_HISTORY_DATABASE, TAL_HISTORY_USER, TAL_HISTORY_PASSWORD.
/// .NET connects with Microsoft.Data.SqlClient (no ODBC driver needed); the ODBC "dsn" and "driver"
/// keys are not used - set server instead. A full connection string may be given as
/// [history] connection_string or TAL_HISTORY_CONNECTION_STRING.
/// </summary>
public sealed record HistorySettings
{
    public bool Enabled { get; init; }
    public string Server { get; init; } = "";
    public string Database { get; init; } = "PBI_Projects";
    public string Auth { get; init; } = "windows";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public bool Encrypt { get; init; } = true;
    public bool TrustServerCertificate { get; init; } = true;
    public int TimeoutSeconds { get; init; } = 15;
    public bool AutoSave { get; init; }
    public bool Background { get; init; } = true;
    public string DefaultSite { get; init; } = "Uploaded files";
    public string? ConnectionString { get; init; }
    public string? Dsn { get; init; }

    public bool Configured => !string.IsNullOrEmpty(ConnectionString) || !string.IsNullOrEmpty(Server);

    public List<string> Missing()
    {
        var list = new List<string>();
        if (!Configured) list.Add(string.IsNullOrEmpty(Dsn) ? "[history] server" : "[history] server (ODBC dsn is not used by the .NET app)");
        if (Auth == "sql" && Username.Length == 0 && ConnectionString is null) list.Add("[history] username");
        if (Auth == "sql" && Password.Length == 0 && ConnectionString is null) list.Add("[history] password");
        return list;
    }

    public static HistorySettings Load(IniSettings ini)
    {
        string auth = ini.GetString(null, "history", "auth", "windows").Trim().ToLowerInvariant();
        if (auth is not ("windows" or "sql")) throw new HistoryDbException("[history] auth must be 'windows' or 'sql'.");
        string site = ini.GetString(null, "history", "default_site", "Uploaded files");
        return new HistorySettings
        {
            Enabled = ini.GetBool("TAL_HISTORY_ENABLED", "history", "enabled", false),
            Server = ini.GetString("TAL_HISTORY_SERVER", "history", "server"),
            Database = ini.GetString("TAL_HISTORY_DATABASE", "history", "database", "PBI_Projects"),
            Auth = auth,
            Username = ini.GetString("TAL_HISTORY_USER", "history", "username"),
            Password = ini.GetString("TAL_HISTORY_PASSWORD", "history", "password"),
            Encrypt = ini.GetBool(null, "history", "encrypt", true),
            TrustServerCertificate = ini.GetBool(null, "history", "trust_server_certificate", true),
            TimeoutSeconds = ini.GetInt(null, "history", "timeout_seconds", 15),
            AutoSave = ini.GetBool(null, "history", "auto_save", false),
            Background = ini.GetBool(null, "history", "background", true),
            DefaultSite = site.Length > 100 ? site[..100] : site,
            ConnectionString = ini.Get("TAL_HISTORY_CONNECTION_STRING", "history", "connection_string"),
            Dsn = ini.Get(null, "history", "dsn"),
        };
    }

    /// <summary>The SqlClient connection string.</summary>
    public string BuildConnectionString()
    {
        if (!string.IsNullOrEmpty(ConnectionString)) return ConnectionString;
        var b = new DbConnectionStringBuilder
        {
            ["Data Source"] = Server,
            ["Initial Catalog"] = Database,
            ["Encrypt"] = Encrypt,
            ["TrustServerCertificate"] = TrustServerCertificate,
            ["Connect Timeout"] = TimeoutSeconds,
            ["Application Name"] = "Extreme Analytics Lab (.NET)",
        };
        if (Auth == "windows") b["Integrated Security"] = true;
        else { b["User ID"] = Username; b["Password"] = Password; }
        return b.ConnectionString;
    }
}

/// <summary>Opens connections to the history database (SQL Server in the app, anything ADO.NET in tests).</summary>
public interface IHistoryConnectionFactory
{
    DbConnection Create(HistorySettings settings);
}
