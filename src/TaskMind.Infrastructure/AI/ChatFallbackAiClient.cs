using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaskMind.Application.Features.Planner.Abstractions;

namespace TaskMind.Infrastructure.AI;

// Keep the primary provider for every workflow except a rate-limited chat completion.
public sealed class ChatFallbackAiClient(GeminiAiClient primary, HttpClient http, IConfiguration config) : IAiClient
{
    public string ProviderName => primary.ProviderName;
    public string ModelName => primary.ModelName;
    public bool IsConfigured => primary.IsConfigured;

    public async Task<AiCompletion> CompleteJsonAsync(AiRequest request, CancellationToken ct)
    {
        var key = config["AI:DeepSeek:ApiKey"];
        try { return await primary.CompleteJsonAsync(request, ct); }
        catch (AiClientException ex) when (ex.Kind == AiErrorKind.RateLimited &&
            request.Kind == AiRequestKind.Chat && !string.IsNullOrWhiteSpace(key)) { }

        ct.ThrowIfCancellationRequested();
        using var message = new HttpRequestMessage(HttpMethod.Post, "https://api.deepseek.com/chat/completions");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        message.Content = JsonContent.Create(new {
            model = config["AI:DeepSeek:Model"] ?? "deepseek-flash",
            messages = new[] {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = request.UserPrompt }
            },
            response_format = new { type = "json_object" },
            max_tokens = 2048,
            thinking = new { type = "disabled" }
        });
        try {
            using var response = await http.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode) {
                var kind = response.StatusCode switch {
                    HttpStatusCode.TooManyRequests => AiErrorKind.RateLimited,
                    HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout => AiErrorKind.Timeout,
                    _ => AiErrorKind.Unavailable
                };
                throw new AiClientException(kind, $"DeepSeek returned HTTP {(int)response.StatusCode}.");
            }
            var reply = await response.Content.ReadFromJsonAsync<Reply>(ct);
            var choice = reply?.Choices?.FirstOrDefault();
            if (choice?.Finish_Reason != "stop" || string.IsNullOrWhiteSpace(choice.Message?.Content))
                throw new AiClientException(AiErrorKind.InvalidResponse, "DeepSeek did not return a complete plan.");
            var usage = reply!.Usage;
            return new(choice.Message.Content, new(usage?.Prompt_Tokens ?? 0, usage?.Completion_Tokens ?? 0, usage?.Total_Tokens ?? 0));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new AiClientException(AiErrorKind.Timeout, "DeepSeek timed out."); }
        catch (HttpRequestException ex)
        { throw new AiClientException(AiErrorKind.Unavailable, "DeepSeek could not be reached.", ex); }
        catch (JsonException ex)
        { throw new AiClientException(AiErrorKind.InvalidResponse, "Invalid DeepSeek response.", ex); }
    }

    private record Reply(Choice[]? Choices, TokenCounts? Usage);
    private record Choice(string? Finish_Reason, Message? Message);
    private record Message(string? Content);
    private record TokenCounts(int Prompt_Tokens, int Completion_Tokens, int Total_Tokens);
}
