using TitaniumAnalytics.Core.Config;

namespace TitaniumAnalytics.AI;

/// <summary>
/// AI settings (Python: ai_settings.py). Same keys and environment variables:
///   OpenAI API key   [openai] api_key  (config.local.ini only)   OPENAI_API_KEY
///   Model            [openai] model                              OPENAI_MODEL
///   Timeout (s)      [openai] timeout_seconds                    OPENAI_TIMEOUT
///   Reference doc    [reports] reference_document                APP_REFERENCE_DOCUMENT
///   Reports folder   [reports] output_folder                     APP_REPORTS_FOLDER
/// New in the .NET version (optional): Azure OpenAI
///   [openai] provider = openai | azure        OPENAI_PROVIDER
///   [openai] endpoint = https://NAME.openai.azure.com   AZURE_OPENAI_ENDPOINT
///   [openai] deployment = gpt-4o-mini         AZURE_OPENAI_DEPLOYMENT
///   [openai] api_version = 2024-10-21         AZURE_OPENAI_API_VERSION
/// The API key is never sent to the browser.
/// </summary>
public sealed record AiSettings
{
    public const string DefaultModel = "gpt-4o-mini";

    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = DefaultModel;
    public double TimeoutSeconds { get; init; } = 90;
    public string Provider { get; init; } = "openai";
    public string? Endpoint { get; init; }
    public string? Deployment { get; init; }
    public string ApiVersion { get; init; } = "2024-10-21";
    public string? ReferenceDocument { get; init; }
    public string? OutputFolder { get; init; }

    public bool AiConfigured => ApiKey.Length > 0 && (Provider != "azure" || !string.IsNullOrEmpty(Endpoint));

    public static AiSettings Load(IniSettings ini) => new()
    {
        ApiKey = ini.GetString("OPENAI_API_KEY", "openai", "api_key"),
        Model = ini.GetString("OPENAI_MODEL", "openai", "model", DefaultModel),
        TimeoutSeconds = ini.GetDouble("OPENAI_TIMEOUT", "openai", "timeout_seconds", 90),
        Provider = ini.GetString("OPENAI_PROVIDER", "openai", "provider", "openai").ToLowerInvariant(),
        Endpoint = ini.Get("AZURE_OPENAI_ENDPOINT", "openai", "endpoint"),
        Deployment = ini.Get("AZURE_OPENAI_DEPLOYMENT", "openai", "deployment"),
        ApiVersion = ini.GetString("AZURE_OPENAI_API_VERSION", "openai", "api_version", "2024-10-21"),
        ReferenceDocument = ini.GetPath("APP_REFERENCE_DOCUMENT", "reports", "reference_document"),
        OutputFolder = ini.GetPath("APP_REPORTS_FOLDER", "reports", "output_folder"),
    };

    /// <summary>What the page may know (Python: public_status).</summary>
    public Dictionary<string, object?> PublicStatus(string mode) => new()
    {
        ["ai_configured"] = AiConfigured,
        ["model"] = Model,
        ["provider"] = Provider,
        ["reference_document"] = ReferenceDocument is null ? null : Path.GetFileName(ReferenceDocument),
        ["reference_found"] = ReferenceDocument is not null && File.Exists(ReferenceDocument),
        ["output_folder"] = OutputFolder is not null && mode == "local" ? OutputFolder : null,
        ["saves_copy"] = OutputFolder is not null && mode == "local",
    };
}
