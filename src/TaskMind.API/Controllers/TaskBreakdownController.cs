using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskMind.Application.Features.Planner.Abstractions;

namespace TaskMind.API.Controllers;

[ApiController, Authorize, Route("api/v1/ai/task-breakdown")]
public class TaskBreakdownController(IAiClient ai, ILogger<TaskBreakdownController> logger) : ControllerBase
{
    public record RequestDto([Required, StringLength(2000)] string Prompt);
    public record Proposal(string Title, int Minutes, string Priority);
    private record Plan(List<Proposal>? Subtasks);

    [HttpPost]
    public async Task<IActionResult> Generate(RequestDto input, CancellationToken ct)
    {
        if (!ai.IsConfigured || ai.ProviderName == "mock")
            return Problem(statusCode: 503, detail: "AI generation is not configured on the server.");

        const string systemPrompt = """Break the user's task into 1 to 12 actionable subtasks in their language. Return only JSON: {"subtasks":[{"title":"...","minutes":30,"priority":"High"}]}. Use High, Medium or Low. Use positive minutes, concise titles and realistic estimates.""";

        try
        {
            var request = new AiRequest(AiRequestKind.TaskBreakdown, systemPrompt, input.Prompt, input.Prompt, HttpContext.TraceIdentifier);
            var result = await ai.CompleteJsonAsync(request, ct);
            
            var plan = JsonSerializer.Deserialize<Plan>(result.Text, JsonSerializerOptions.Web);
            if (plan?.Subtasks is not { Count: > 0 and <= 12 } rows ||
                rows.Any(t => t is null || string.IsNullOrWhiteSpace(t.Title) || t.Title.Length > 200 ||
                    t.Minutes <= 0 || t.Priority is not ("High" or "Medium" or "Low")))
                return Problem(statusCode: 502, detail: "Invalid AI response. Try generating again.");
            
            return Ok(rows);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return Problem(statusCode: 504, detail: "Generation timed out. Try again."); }
        catch (AiClientException ex)
        {
            logger.LogWarning(ex, "AI generation failed for task breakdown");
            return ex.Kind switch {
                AiErrorKind.Timeout => Problem(statusCode: 504, detail: "Generating subtasks timed out. Try again."),
                AiErrorKind.RateLimited => Problem(statusCode: 429, detail: "The AI provider's quota has been reached. Try again later."),
                AiErrorKind.Unavailable => Problem(statusCode: 503, detail: "The AI provider is temporarily unavailable. Try again shortly."),
                _ => Problem(statusCode: 502, detail: "The AI provider could not return a usable plan. Try generating again.")
            };
        }
        catch (JsonException)
        { return Problem(statusCode: 502, detail: "Invalid AI response. Try generating again."); }
    }
}
