namespace JobHunter.Application.Cvs;

/// <summary>Stores CV files outside the web root. Paths are opaque and never user-controlled.</summary>
public interface ICvFileStorage
{
    Task<string> SaveAsync(string userId, Stream content, string extension, CancellationToken ct = default);
    Stream Open(string storedPath);
    void Delete(string storedPath);
}

public interface ICvTextExtractor
{
    /// <summary>Extracts plain text from a PDF or DOCX stream.</summary>
    string ExtractText(Stream content, string extension);
}

/// <summary>Provider-neutral LLM access. Implementations must not log prompts or responses.</summary>
public interface ILlmClient
{
    bool IsConfigured { get; }
    Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default);
}

public interface ICvParser
{
    Task<CvData> ParseAsync(string cvText, CancellationToken ct = default);
}
