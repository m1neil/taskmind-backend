using MediatR;
using TaskMind.Application.Common;
using TaskMind.Application.Common.Interfaces;
using TaskMind.Application.Features.Analytics.DTOs;
using TaskMind.Application.Features.Planner.Abstractions;
using TaskMind.Application.Features.Planner.Services;
using TaskStatus = TaskMind.Domain.Enums.TaskStatus;

namespace TaskMind.Application.Features.Analytics.Queries.GetOverview;

/// <summary>
/// Builds one consistent analytics snapshot: the last seven local days of results
/// and the next seven local days of planned load.
/// </summary>
public sealed class GetAnalyticsOverviewQueryHandler
    : IRequestHandler<GetAnalyticsOverviewQuery, Result<AnalyticsOverviewResponse>>
{
    private const int HistoryDays = 7;
    private const int ForecastDays = 7;
    private const string UncategorizedColor = "#7C8598";

    private readonly ITaskRepository _taskRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly IPlannerSnapshotProvider _snapshotProvider;
    private readonly DayPlanner _planner;
    private readonly ICurrentUserService _currentUserService;
    private readonly TimeProvider _timeProvider;

    public GetAnalyticsOverviewQueryHandler(
        ITaskRepository taskRepository,
        ICategoryRepository categoryRepository,
        IPlannerSnapshotProvider snapshotProvider,
        DayPlanner planner,
        ICurrentUserService currentUserService,
        TimeProvider timeProvider)
    {
        _taskRepository = taskRepository;
        _categoryRepository = categoryRepository;
        _snapshotProvider = snapshotProvider;
        _planner = planner;
        _currentUserService = currentUserService;
        _timeProvider = timeProvider;
    }

    public async Task<Result<AnalyticsOverviewResponse>> Handle(
        GetAnalyticsOverviewQuery request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserId;
        if (userId == Guid.Empty)
        {
            return Result.Failure<AnalyticsOverviewResponse>(Error.Unauthorized("User not authenticated"));
        }

        if (!TimeZoneResolver.TryResolve(request.TimeZone, out var timeZone, out var timeZoneError))
        {
            return Result.Failure<AnalyticsOverviewResponse>(Error.InvalidRequest(timeZoneError));
        }

        var nowUtc = request.Now.HasValue
            ? NormalizeUtc(request.Now.Value)
            : _timeProvider.GetUtcNow().UtcDateTime;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone);
        var today = DateOnly.FromDateTime(localNow);

        var historyStart = today.AddDays(-(HistoryDays - 1));
        var historyStartUtc = ToUtc(historyStart, timeZone);
        var historyEndUtc = ToUtc(today.AddDays(1), timeZone);

        var createdTasks = await _taskRepository.GetTasksCreatedInRangeAsync(
            userId, historyStartUtc, historyEndUtc, cancellationToken);
        var completedTasks = await _taskRepository.GetTasksCompletedInRangeAsync(
            userId, historyStartUtc, historyEndUtc, cancellationToken);
        var overdueTasks = await _taskRepository.CountOverdueTasksAsync(
            userId, nowUtc, cancellationToken);

        var completedCreated = createdTasks.Count(t => t.Status == TaskStatus.Done);

        // A task finished this week may have been created earlier. Count every
        // task that was created or completed in the window so finishing an older
        // task still contributes to the completion rate.
        var trackedTasks = completedTasks
            .Concat(createdTasks)
            .DistinctBy(t => t.Id)
            .ToList();
        var completedTracked = trackedTasks.Count(t => t.Status == TaskStatus.Done);
        var completionRate = trackedTasks.Count == 0
            ? (double?)null
            : Math.Round(100.0 * completedTracked / trackedTasks.Count, 1);

        var tasksWithEstimate = completedTasks
            .Where(t => t.EstimatedTimeMinutes is > 0)
            .Select(t => t.EstimatedTimeMinutes!.Value)
            .ToList();
        int? averageEstimate = tasksWithEstimate.Count == 0
            ? null
            : (int)Math.Round(tasksWithEstimate.Average(), MidpointRounding.AwayFromZero);

        var response = new AnalyticsOverviewResponse
        {
            Period = new AnalyticsOverviewPeriod
            {
                Start = historyStart,
                End = today,
                ForecastStart = today,
                ForecastEnd = today.AddDays(ForecastDays - 1)
            },
            Summary = new AnalyticsOverviewSummary
            {
                CreatedTasks = createdTasks.Count,
                CompletedCreatedTasks = completedCreated,
                TrackedTasks = trackedTasks.Count,
                CompletedTrackedTasks = completedTracked,
                CompletionRate = completionRate,
                CompletedTasks = completedTasks.Count,
                AverageEstimatedMinutes = averageEstimate,
                CompletedWithEstimate = tasksWithEstimate.Count,
                OverdueTasks = overdueTasks
            },
            CompletionByDay = BuildCompletionByDay(completedTasks, historyStart, timeZone),
            Categories = await BuildCategoriesAsync(completedTasks, cancellationToken)
        };

        var upcomingResult = await BuildUpcomingLoadAsync(
            userId, today, nowUtc, request.TimeZone!, cancellationToken);

        if (upcomingResult.IsFailure)
        {
            return Result.Failure<AnalyticsOverviewResponse>(upcomingResult.Error);
        }

        response.UpcomingLoad = upcomingResult.Value;

        return Result.Success(response);
    }

    private static List<CompletionDayItem> BuildCompletionByDay(
        IReadOnlyCollection<Domain.Entities.Task> completedTasks,
        DateOnly historyStart,
        TimeZoneInfo timeZone)
    {
        return Enumerable.Range(0, HistoryDays)
            .Select(offset =>
            {
                var date = historyStart.AddDays(offset);
                var count = completedTasks.Count(t =>
                    t.CompletedAt.HasValue && LocalDate(t.CompletedAt.Value, timeZone) == date);

                return new CompletionDayItem { Date = date, Completed = count };
            })
            .ToList();
    }

    private async Task<List<CategoryShareItem>> BuildCategoriesAsync(
        IReadOnlyCollection<Domain.Entities.Task> completedTasks,
        CancellationToken cancellationToken)
    {
        if (completedTasks.Count == 0)
        {
            return new List<CategoryShareItem>();
        }

        var categories = (await _categoryRepository.GetAllAsync(cancellationToken))
            .ToDictionary(c => c.Id);
        var groups = completedTasks
            .GroupBy(t => t.CategoryId)
            .Select(group =>
            {
                var category = group.Key.HasValue && categories.TryGetValue(group.Key.Value, out var found)
                    ? found
                    : null;

                return new
                {
                    Name = category?.Name ?? "Uncategorized",
                    Color = category?.Color.Value ?? UncategorizedColor,
                    Count = group.Count()
                };
            })
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();

        var percents = AllocatePercents(groups.Select(item => item.Count).ToArray());

        return groups
            .Select((item, index) => new CategoryShareItem
            {
                Name = item.Name,
                Color = item.Color,
                Count = item.Count,
                Percent = percents[index]
            })
            .ToList();
    }

    private async Task<Result<List<UpcomingLoadDay>>> BuildUpcomingLoadAsync(
        Guid userId,
        DateOnly today,
        DateTime nowUtc,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        var days = new List<UpcomingLoadDay>(ForecastDays);
        var now = new DateTimeOffset(nowUtc, TimeSpan.Zero);

        for (var offset = 0; offset < ForecastDays; offset++)
        {
            var date = today.AddDays(offset);
            var snapshotResult = await _snapshotProvider.BuildAsync(
                userId, date, timeZoneId, cancellationToken);

            if (snapshotResult.IsFailure)
            {
                return Result.Failure<List<UpcomingLoadDay>>(snapshotResult.Error);
            }

            var plan = _planner.Compute(snapshotResult.Value, now);
            var metrics = plan.Metrics;

            days.Add(new UpcomingLoadDay
            {
                Date = date,
                LoadPercent = metrics.LoadPercent,
                CapacityMinutes = metrics.CapacityMinutes,
                BusyMinutes = Math.Max(0, metrics.CapacityMinutes - metrics.FreeMinutes),
                FreeMinutes = metrics.FreeMinutes,
                UnscheduledTasks = plan.Unscheduled.Count,
                IsToday = offset == 0
            });
        }

        return Result.Success(days);
    }

    private static int[] AllocatePercents(IReadOnlyList<int> counts)
    {
        var total = counts.Sum();
        if (total == 0)
        {
            return new int[counts.Count];
        }

        var exact = counts.Select(count => count * 100.0 / total).ToArray();
        var result = exact.Select(value => (int)Math.Floor(value)).ToArray();
        var remaining = 100 - result.Sum();

        var order = Enumerable.Range(0, counts.Count)
            .OrderByDescending(index => exact[index] - result[index])
            .ThenBy(index => index)
            .ToList();

        for (var i = 0; i < remaining; i++)
        {
            result[order[i]]++;
        }

        return result;
    }

    private static DateOnly LocalDate(DateTime utcValue, TimeZoneInfo timeZone)
    {
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(NormalizeUtc(utcValue), timeZone));
    }

    private static DateTime ToUtc(DateOnly localDate, TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(
            localDate.ToDateTime(TimeOnly.MinValue),
            DateTimeKind.Unspecified);

        // Some zones move their clocks at midnight. Use the earliest valid
        // instant for a skipped local midnight and the standard offset for an
        // ambiguous one instead of failing the whole dashboard.
        if (timeZone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        var offset = timeZone.IsAmbiguousTime(local)
            ? timeZone.GetAmbiguousTimeOffsets(local).Max()
            : timeZone.GetUtcOffset(local);

        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
