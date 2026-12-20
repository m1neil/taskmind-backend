namespace TaskMind.Application.Features.Planner.Abstractions;

public enum AiRequestKind
{
    Analysis = 0,
    Suggestion = 1,
    TaskBreakdown = 2,
    Chat = 3
}

public sealed record AiRequest(
    AiRequestKind Kind,
    string SystemPrompt,
    string UserPrompt,
    string ContextJson,
    string? CorrelationId);

public sealed record AiTokenUsage(
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens)
{
    public static readonly AiTokenUsage Empty = new(0, 0, 0);
}

public sealed record AiCompletion(string Text, AiTokenUsage Usage);

public enum AiErrorKind
{
    Unavailable = 0,
    Timeout = 1,
    ProviderError = 2,
    InvalidResponse = 3,
    RateLimited = 4
}

public sealed class AiClientException : Exception
{
    public AiErrorKind Kind { get; }

    public AiClientException(AiErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }
}

/// <summary>
/// Provider transport. It only returns raw JSON text; planning, validation and metrics stay on the server.
/// </summary>
public interface IAiClient
{
    bool IsConfigured { get; }

    string ProviderName { get; }

    string ModelName { get; }

    Task<AiCompletion> CompleteJsonAsync(AiRequest request, CancellationToken cancellationToken);
}

public interface IPlannerAiRequestCoalescer
{
    Task<AiCompletion> GetOrCreateAsync(
        string key,
        Func<CancellationToken, Task<AiCompletion>> factory,
        CancellationToken cancellationToken);
}
