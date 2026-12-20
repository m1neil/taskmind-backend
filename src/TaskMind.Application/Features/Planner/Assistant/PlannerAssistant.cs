using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using TaskMind.Application.Common;
using TaskMind.Application.Common.Interfaces;
using TaskMind.Application.Features.Planner.Abstractions;
using TaskMind.Application.Features.Planner.DTOs;
using TaskMind.Application.Features.Planner.Models;
using TaskMind.Application.Features.Planner.Services;

namespace TaskMind.Application.Features.Planner.Assistant;

/// <summary>
/// Orchestrates the assistant request: prompt, provider call, validation, soft preferences,
/// server-side placement and a fresh comparison. It never writes to persistence.
/// </summary>
public sealed class PlannerAssistant
{
    private readonly DayPlanner _planner;
    private readonly PlanValidator _validator;
    private readonly IAiClient _aiClient;
    private readonly IPlannerAiRequestCoalescer _coalescer;
    private readonly IRequestContext _requestContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PlannerAssistant> _logger;

    public PlannerAssistant(
        DayPlanner planner,
        PlanValidator validator,
        IAiClient aiClient,
        IPlannerAiRequestCoalescer coalescer,
        IRequestContext requestContext,
        TimeProvider timeProvider,
        ILogger<PlannerAssistant> logger)
    {
        _planner = planner;
        _validator = validator;
        _aiClient = aiClient;
        _coalescer = coalescer;
        _requestContext = requestContext;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<Result<AssistantResponse>> RunAsync(
        PlannerSnapshot snapshot,
        DayPlanComputation basePlan,
        string basePlanVersion,
        PlanAssistantRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(basePlan);

        var mode = request.Mode?.Trim().ToLowerInvariant();
        var kind = mode == "analyze" ? AiRequestKind.Analysis : AiRequestKind.Suggestion;

        var startedAt = Stopwatch.GetTimestamp();
        var now = _timeProvider.GetUtcNow();
        var contextJson = PlannerContextBuilder.Build(snapshot, basePlan, now, request.Locale);
        var systemPrompt = PlannerPromptBuilder.BuildSystemPrompt(kind);
        var userPrompt = PlannerPromptBuilder.BuildUserPrompt(kind, request.Instruction, request.Locale, contextJson);

        var coalescingKey = BuildCoalescingKey(
            snapshot.UserId,
            snapshot.Date,
            snapshot.TimeZoneId,
            basePlanVersion,
            mode ?? string.Empty,
            request.Instruction,
            request.Locale);

        AiCompletion completion;
        try
        {
            completion = await _coalescer.GetOrCreateAsync(
                coalescingKey,
                token => _aiClient.CompleteJsonAsync(
                    new AiRequest(kind, systemPrompt, userPrompt, contextJson, _requestContext.RequestId),
                    token),
                cancellationToken);
        }
        catch (AiClientException exception)
        {
            _logger.LogWarning(
                "Planner assistant provider call failed. RequestId={RequestId} Mode={Mode} Provider={Provider} Model={Model} Error={ErrorKind}",
                _requestContext.RequestId,
                mode,
                _aiClient.ProviderName,
                _aiClient.ModelName,
                exception.Kind);

            return Result.Failure<AssistantResponse>(MapAiError(exception.Kind));
        }

        var intentResult = _validator.Validate(completion.Text, snapshot, kind);
        if (intentResult.IsFailure)
        {
            LogCompleted(mode, "invalid_ai_response", startedAt, completion.Usage);
            return Result.Failure<AssistantResponse>(intentResult.Error);
        }

        var intent = intentResult.Value;

        if (kind == AiRequestKind.Analysis)
        {
            var insights = MergeInsights(BuildServerInsights(snapshot, basePlan), intent.Insights);
            var summary = intent.Summary ?? BuildAnalysisSummary(basePlan);

            LogCompleted(mode, "analysis", startedAt, completion.Usage);

            return Result.Success(new AssistantResponse(
                basePlanVersion,
                "analysis",
                summary,
                insights,
                Array.Empty<PlanChangeDto>(),
                null));
        }

        if (!intent.Feasible)
        {
            var reason = intent.Reason
                ?? "The requested change cannot be satisfied without breaking the working hours, fixed events, durations or breaks.";
            var insights = MergeInsights(BuildServerInsights(snapshot, basePlan), intent.Insights);

            LogCompleted(mode, "no_change", startedAt, completion.Usage);

            return Result.Success(new AssistantResponse(
                basePlanVersion,
                "no_change",
                reason,
                insights,
                Array.Empty<PlanChangeDto>(),
                null));
        }

        var preferences = new PlannerPreferences(
            intent.Order,
            intent.PreferredWindows.ToDictionary(
                w => w.TaskId,
                w => new PreferredWindow(w.StartMinute, w.EndMinute)),
            intent.AvoidWindows);

        // Recompute after the provider call so no proposed interval starts in the past.
        var proposedPlan = _planner.Compute(snapshot, _timeProvider.GetUtcNow(), preferences);
        var changes = PlanDiff.Compute(basePlan, proposedPlan, intent.ChangeReasons);

        var serverInsights = BuildServerInsights(snapshot, basePlan);
        var mergedInsights = MergeInsights(serverInsights, intent.Insights);

        if (changes.Count == 0)
        {
            var summary = intent.Summary ?? "The requested change does not alter the plan.";

            LogCompleted(mode, "no_change", startedAt, completion.Usage);

            return Result.Success(new AssistantResponse(
                basePlanVersion,
                "no_change",
                summary,
                mergedInsights,
                Array.Empty<PlanChangeDto>(),
                null));
        }

        var proposedDto = PlanMapper.ToDto(proposedPlan, basePlanVersion);
        var proposalSummary = intent.Summary ?? BuildProposalSummary(changes);

        LogCompleted(mode, "proposal", startedAt, completion.Usage);

        return Result.Success(new AssistantResponse(
            basePlanVersion,
            "proposal",
            proposalSummary,
            mergedInsights,
            changes,
            proposedDto));
    }

    private void LogCompleted(string? mode, string outcome, long startedAt, AiTokenUsage usage)
    {
        var elapsed = Stopwatch.GetElapsedTime(startedAt);

        _logger.LogInformation(
            "Planner assistant completed. RequestId={RequestId} Mode={Mode} Provider={Provider} Model={Model} Outcome={Outcome} DurationMs={DurationMs} PromptTokens={PromptTokens} CompletionTokens={CompletionTokens} TotalTokens={TotalTokens}",
            _requestContext.RequestId,
            mode,
            _aiClient.ProviderName,
            _aiClient.ModelName,
            outcome,
            (long)elapsed.TotalMilliseconds,
            usage.PromptTokens,
            usage.CompletionTokens,
            usage.TotalTokens);
    }

    private static Error MapAiError(AiErrorKind kind) => kind switch
    {
        AiErrorKind.Unavailable => Error.AiUnavailable(),
        AiErrorKind.Timeout => Error.AiTimeout(),
        AiErrorKind.RateLimited => Error.RateLimited(),
        AiErrorKind.ProviderError => Error.AiProviderError(),
        AiErrorKind.InvalidResponse => Error.InvalidAiResponse(),
        _ => Error.AiProviderError()
    };

    private static string BuildCoalescingKey(
        Guid userId,
        DateOnly date,
        string timeZone,
        string planVersion,
        string mode,
        string? instruction,
        string? locale)
    {
        var raw = string.Join(
            '|',
            userId.ToString(),
            date.ToString("yyyy-MM-dd"),
            timeZone,
            planVersion,
            mode,
            instruction ?? string.Empty,
            locale ?? string.Empty);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash);
    }

    private static IReadOnlyList<InsightDto> BuildServerInsights(
        PlannerSnapshot snapshot,
        DayPlanComputation plan)
    {
        var insights = new List<InsightDto>();

        var hasTaskBlocks = plan.Blocks.Any(b => b.Kind == PlanBlockKind.Task);
        if (!hasTaskBlocks)
        {
            insights.Add(new InsightDto(
                "load",
                "No active tasks are scheduled for this day.",
                null,
                null));
        }
        else if (plan.Metrics.LoadPercent >= 80)
        {
            insights.Add(new InsightDto(
                "load",
                $"The day is {plan.Metrics.LoadPercent}% loaded: {plan.Metrics.CapacityMinutes} available minutes, {plan.Metrics.FreeMinutes} free.",
                null,
                null));
        }

        foreach (var unscheduled in plan.Unscheduled)
        {
            var reason = unscheduled.Reason switch
            {
                "working_time_over" => "the working day has ended",
                "day_full" => "the day is full",
                "no_continuous_window" => "there is no continuous free window, even with the required break",
                _ => "there is not enough free time"
            };

            insights.Add(new InsightDto(
                "unscheduled",
                $"\"{unscheduled.Title}\" did not fit: {reason}. The largest free window is {unscheduled.LargestFreeWindowMinutes} minutes.",
                new[] { unscheduled.TaskId },
                null));
        }

        foreach (var block in plan.Blocks.Where(b => b.Kind == PlanBlockKind.Event && b.HasConflict == true && b.SourceId.HasValue))
        {
            insights.Add(new InsightDto(
                "conflict",
                "This event overlaps another event.",
                null,
                new[] { block.SourceId!.Value }));
        }

        foreach (var block in plan.Blocks.Where(b => b.Kind == PlanBlockKind.Task && b.UsesDefaultEstimate == true && b.SourceId.HasValue))
        {
            insights.Add(new InsightDto(
                "estimate",
                $"\"{block.Title}\" uses the default {snapshot.Rules.DefaultEstimateMinutes}-minute estimate.",
                new[] { block.SourceId!.Value },
                null));
        }

        return insights;
    }

    private static IReadOnlyList<InsightDto> MergeInsights(
        IEnumerable<InsightDto> serverInsights,
        IEnumerable<InsightDto> aiInsights)
    {
        var result = new List<InsightDto>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var insight in serverInsights.Concat(aiInsights))
        {
            var key = insight.Type + "|" + insight.Message;
            if (!seen.Add(key))
            {
                continue;
            }

            result.Add(insight);

            if (result.Count >= 20)
            {
                break;
            }
        }

        return result;
    }

    private static string BuildAnalysisSummary(DayPlanComputation plan)
    {
        return $"The day has {plan.Metrics.CapacityMinutes} available minutes, {plan.Metrics.FreeMinutes} free minutes and a {plan.Metrics.LoadPercent}% load. " +
               $"{plan.Metrics.ScheduledTaskCount} tasks are scheduled and {plan.Unscheduled.Count} did not fit.";
    }

    private static string BuildProposalSummary(IReadOnlyList<PlanChangeDto> changes)
    {
        var dropped = changes.Count(c => c.From is not null && c.To is null);
        var added = changes.Count(c => c.From is null && c.To is not null);
        var moved = changes.Count - dropped - added;

        return $"The assistant changed {changes.Count} task placement(s): {moved} moved, {dropped} dropped, {added} added.";
    }
}
