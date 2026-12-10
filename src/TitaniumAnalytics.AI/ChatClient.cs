using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TitaniumAnalytics.AI;

/// <summary>A failure that is safe to show on the page (never contains the key).</summary>
public sealed class AiException(string message) : Exception(message);

/// <summary>One chat completion: system prompt + user message -> text.</summary>
public interface IChatModel
{
    string ModelName { get; }
    Task<string> CompleteAsync(string system, string user, bool jsonObject, CancellationToken ct = default);
}

/// <summary>
/// OpenAI (api.openai.com) or Azure OpenAI chat completions over HttpClient (Python: report_ai.post_openai).
/// On a short rate limit it waits (Retry-After, at most 20 s) and tries once more; "no credit left"
/// (insufficient_quota) is reported at once because waiting does not help.
/// </summary>
public sealed class OpenAiChatModel(HttpClient http, AiSettings settings) : IChatModel
{
    public const string OpenAiUrl = "https://api.openai.com/v1/chat/completions";
    public string ModelName => settings.Provider == "azure" ? settings.Deployment ?? settings.Model : settings.Model;

    string Url => settings.Provider == "azure"
        ? $"{settings.Endpoint!.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(settings.Deployment ?? settings.Model)}/chat/completions?api-version={settings.ApiVersion}"
        : OpenAiUrl;

    public async Task<string> CompleteAsync(string system, string user, bool jsonObject, CancellationToken ct = default)
    {
        if (!settings.AiConfigured) throw new AiException("no OpenAI API key is set ([openai] api_key in config.local.ini)");
        var payload = new JsonObject
        {
            ["temperature"] = 0.2,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user },
            },
        };
        if (settings.Provider != "azure") payload["model"] = settings.Model;
        if (jsonObject) payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        string body = payload.ToJsonString();

        for (int attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (settings.Provider == "azure") req.Headers.Add("api-key", settings.ApiKey);
            else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
            HttpResponseMessage r;
            try { r = await http.SendAsync(req, cts.Token); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new AiException($"could not reach OpenAI ({ex.GetType().Name})");
            }
            using (r)
            {
                string text = await r.Content.ReadAsStringAsync(ct);
                if (r.StatusCode == HttpStatusCode.Unauthorized) throw new AiException("OpenAI rejected the API key");
                if ((int)r.StatusCode == 429)
                {
                    var (msg, retry) = Reason429(text);
                    if (!retry || attempt == 2) throw new AiException(msg);
                    double wait = r.Headers.RetryAfter?.Delta?.TotalSeconds ?? 5;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 1, 20)), ct);
                    continue;
                }
                if ((int)r.StatusCode >= 400) throw new AiException($"OpenAI returned HTTP {(int)r.StatusCode}");
                try
                {
                    var doc = JsonNode.Parse(text)!;
                    return doc["choices"]![0]!["message"]!["content"]!.GetValue<string>().Trim();
                }
                catch (Exception) { throw new AiException("OpenAI returned an unexpected answer"); }
            }
        }
    }

    /// <summary>(message, worth retrying) for an HTTP 429 (Python: openai_429_reason).</summary>
    public static (string Message, bool Retry) Reason429(string body)
    {
        string code = "", message = "";
        try
        {
            var err = JsonNode.Parse(body)?["error"];
            code = err?["code"]?.ToString() ?? err?["type"]?.ToString() ?? "";
            message = err?["message"]?.ToString() ?? "";
        }
        catch (JsonException) { }
        if (code.Contains("insufficient_quota") || (message.Contains("quota", StringComparison.OrdinalIgnoreCase) && !code.Contains("rate")))
            return ("OpenAI says the account has no credit left (insufficient quota) - add a payment method or credit at " +
                    "platform.openai.com > Settings > Billing, or use a key from a project that has credit", false);
        return ("OpenAI rate limit reached (too many requests in a short time) - wait a minute and try again", true);
    }
}
