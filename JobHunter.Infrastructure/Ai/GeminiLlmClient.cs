using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobHunter.Application.Cvs;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Ai;

public class GeminiOptions
{
    public string ApiKey { get; set; } = "";        // keep in user-secrets
    /// <summary>Model id to call, for example one of the Gemini Flash models. Left empty on purpose: set it to a model your key can use.</summary>
    public string Model { get; set; } = "";
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/";
    public int MaxOutputTokens { get; set; } = 2048;
    public double Temperature { get; set; } = 0.2;
    /// <summary>Outbound request budget. Free keys have low limits; lower this if you see 429 errors.</summary>
    public int RequestsPerMinute { get; set; } = 10;
}

/// <summary>
/// ILlmClient backed by the Gemini generateContent API. Every JobHunter prompt asks for a JSON object, so JSON mode is on.
/// The key travels in a header (never in the URL); prompts, responses and the key are never logged.
/// </summary>
public partial class GeminiLlmClient(HttpClient http, IOptions<GeminiOptions> options) : ILlmClient
{
    private readonly GeminiOptions _o = options.Value;

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,80}$")]
    private static partial Regex ModelName();

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_o.ApiKey) && ModelName().IsMatch(_o.Model ?? "");

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("The AI provider is not configured.");

        using var req = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{_o.Model}:generateContent")
        {
            Content = JsonContent.Create(new
            {
                systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = userPrompt } } } },
                generationConfig = new
                {
                    responseMimeType = "application/json",
                    maxOutputTokens = _o.MaxOutputTokens,
                    temperature = _o.Temperature
                }
            })
        };
        req.Headers.Add("x-goog-api-key", _o.ApiKey);

        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"The AI provider returned an error ({(int)res.StatusCode}).");

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return ExtractText(doc.RootElement);
    }

    public static string ExtractText(JsonElement root)
    {
        if (root.TryGetProperty("promptFeedback", out var fb) && fb.TryGetProperty("blockReason", out _))
            throw new InvalidOperationException("The AI provider blocked the request.");

        if (root.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array)
            foreach (var c in cands.EnumerateArray())
            {
                if (!c.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)) continue;
                var sb = new StringBuilder();
                foreach (var p in parts.EnumerateArray())
                    if (p.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) sb.Append(t.GetString());
                if (sb.Length > 0) return sb.ToString();
            }
        throw new InvalidOperationException("The AI provider returned no text.");
    }
}
