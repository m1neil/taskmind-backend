using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskMind.Application.Features.Planner.Abstractions;
using TaskMind.Infrastructure.Configuration;

namespace TaskMind.Infrastructure.AI;

/// <summary>
/// Google Gemini AI client for the planner assistant.
/// </summary>
public sealed class GeminiAiClient : IAiClient
{
    private readonly HttpClient _httpClient;
    private readonly GeminiSettings _settings;
    private readonly ILogger<GeminiAiClient> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public GeminiAiClient(
        HttpClient httpClient,
        IOptions<GeminiSettings> settings,
        ILogger<GeminiAiClient> logger)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
        _logger = logger;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_settings.ApiKey);

    public string ProviderName => "gemini";

    public string ModelName => _settings.Model ?? "gemini-1.5-flash";

    public async Task<AiCompletion> CompleteJsonAsync(AiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!IsConfigured)
        {
            throw new AiClientException(
                AiErrorKind.Unavailable,
                "The Gemini API key is not configured.");
        }

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[]
                    {
                        new { text = _settings.SystemPrompt ?? request.SystemPrompt },
                        new { text = request.UserPrompt }
                    }
                }
            },
            generationConfig = new
            {
                temperature = _settings.Temperature,
                maxOutputTokens = _settings.MaxOutputTokens,
                responseMimeType = "application/json"
            }
        };

        var preferredModel = request.Kind switch {
            AiRequestKind.TaskBreakdown => _settings.TaskBreakdownModel,
            AiRequestKind.Chat => _settings.ChatModel,
            _ => null
        };
        var model = string.IsNullOrWhiteSpace(preferredModel) ? ModelName : preferredModel;
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={_settings.ApiKey}";

        HttpResponseMessage response;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(_settings.TimeoutSeconds));

            response = await _httpClient.PostAsJsonAsync(url, requestBody, JsonOptions, cts.Token);
            if (request.Kind == AiRequestKind.TaskBreakdown && response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                var after = response.Headers.RetryAfter;
                var delay = after?.Delta ?? (after?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(2);
                if (delay <= TimeSpan.FromSeconds(5))
                {
                    response.Dispose();
                    await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, cts.Token);
                    response = await _httpClient.PostAsJsonAsync(url, requestBody, JsonOptions, cts.Token);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiClientException(AiErrorKind.Timeout, "The Gemini request timed out.");
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Gemini HTTP request failed. CorrelationId={CorrelationId}", request.CorrelationId);
            throw new AiClientException(AiErrorKind.Unavailable, "The Gemini provider could not be reached.", exception);
        }

        using var completedResponse = response;
        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
            throw new AiClientException(AiErrorKind.Timeout, "The Gemini request timed out.");

        if ((int)response.StatusCode >= 500)
            throw new AiClientException(AiErrorKind.Unavailable, "Gemini is temporarily unavailable.");

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new AiClientException(AiErrorKind.RateLimited, "The Gemini rate limit was exceeded.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorText = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "Gemini returned {StatusCode}. CorrelationId={CorrelationId} Error={Error}",
                (int)response.StatusCode,
                request.CorrelationId,
                errorText);

            throw new AiClientException(AiErrorKind.ProviderError, $"Gemini returned {response.StatusCode}.");
        }

        GeminiResponse? geminiResponse;
        try
        {
            geminiResponse = await response.Content.ReadFromJsonAsync<GeminiResponse>(JsonOptions, cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new AiClientException(AiErrorKind.InvalidResponse, "The Gemini response was not valid JSON.", exception);
        }

        if (geminiResponse?.Candidates is null or { Length: 0 })
        {
            throw new AiClientException(AiErrorKind.InvalidResponse, "Gemini returned no candidates.");
        }

        var candidate = geminiResponse.Candidates[0];
        var text = candidate.Content?.Parts?.FirstOrDefault()?.Text;

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new AiClientException(AiErrorKind.InvalidResponse, "Gemini returned empty text.");
        }

        var usage = new AiTokenUsage(
            geminiResponse.UsageMetadata?.PromptTokenCount ?? 0,
            geminiResponse.UsageMetadata?.CandidatesTokenCount ?? 0,
            geminiResponse.UsageMetadata?.TotalTokenCount ?? 0);

        return new AiCompletion(text, usage);
    }

    private sealed class GeminiResponse
    {
        public GeminiCandidate[]? Candidates { get; set; }
        public GeminiUsageMetadata? UsageMetadata { get; set; }
    }

    private sealed class GeminiCandidate
    {
        public GeminiContent? Content { get; set; }
    }

    private sealed class GeminiContent
    {
        public GeminiPart[]? Parts { get; set; }
    }

    private sealed class GeminiPart
    {
        public string? Text { get; set; }
    }

    private sealed class GeminiUsageMetadata
    {
        public int PromptTokenCount { get; set; }
        public int CandidatesTokenCount { get; set; }
        public int TotalTokenCount { get; set; }
    }
}
