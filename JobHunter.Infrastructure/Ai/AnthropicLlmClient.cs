using System.Net.Http.Json;
using System.Text.Json;
using JobHunter.Application.Cvs;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Ai;

public class LlmOptions
{
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "claude-sonnet-5-5";
    public string BaseUrl { get; set; } = "https://api.anthropic.com/";
    public int MaxTokens { get; set; } = 2048;
    /// <summary>Which AI provider JobHunter uses: "Anthropic" (default) or "Gemini". The keys below belong to Anthropic.</summary>
    public string Provider { get; set; } = "Anthropic";
    public int RequestsPerMinute { get; set; } = 50;
}

/// <summary>ILlmClient backed by the Anthropic Messages API. Never logs prompts, responses or the key.</summary>
public class AnthropicLlmClient(HttpClient http, IOptions<LlmOptions> options) : ILlmClient
{
    private readonly LlmOptions _o = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_o.ApiKey);

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("The AI provider is not configured.");

        using var req = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
        {
            Content = JsonContent.Create(new
            {
                model = _o.Model,
                max_tokens = _o.MaxTokens,
                system = systemPrompt,
                messages = new[] { new { role = "user", content = userPrompt } }
            })
        };
        req.Headers.Add("x-api-key", _o.ApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"The AI provider returned an error ({(int)res.StatusCode}).");

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        foreach (var block in doc.RootElement.GetProperty("content").EnumerateArray())
            if (block.TryGetProperty("text", out var t)) return t.GetString() ?? "";
        throw new InvalidOperationException("The AI provider returned no text.");
    }
}
