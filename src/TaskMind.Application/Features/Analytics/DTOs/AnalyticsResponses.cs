namespace TaskMind.Application.Features.Analytics.DTOs;

public class AnalyticsSummaryResponse
{
    public int TotalTasks { get; set; }
    public int CompletedTasks { get; set; }
    public double CompletionRate { get; set; }
    public int OverdueTasks { get; set; }
    public double HoursTracked { get; set; }
}

public class CompletionChartResponse
{
    public List<string> Labels { get; set; } = new();
    public List<int> Completed { get; set; } = new();
    public List<int> Created { get; set; } = new();
}

public class DailyLoadResponse
{
    public List<string> Dates { get; set; } = new();
    public List<double> LoadPercent { get; set; } = new();
}

public class CategoryAnalyticsItem
{
    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = string.Empty;
    public int TotalTasks { get; set; }
    public int CompletedTasks { get; set; }
    public double HoursSpent { get; set; }
}

public class ByCategoryResponse
{
    public List<CategoryAnalyticsItem> Categories { get; set; } = new();
}

public class AnalyticsOverviewPeriod
{
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public DateOnly ForecastStart { get; set; }
    public DateOnly ForecastEnd { get; set; }
}

public class AnalyticsOverviewSummary
{
    public int CreatedTasks { get; set; }
    public int CompletedCreatedTasks { get; set; }
    public int TrackedTasks { get; set; }
    public int CompletedTrackedTasks { get; set; }
    public double? CompletionRate { get; set; }
    public int CompletedTasks { get; set; }
    public int? AverageEstimatedMinutes { get; set; }
    public int CompletedWithEstimate { get; set; }
    public int OverdueTasks { get; set; }
}

public class CompletionDayItem
{
    public DateOnly Date { get; set; }
    public int Completed { get; set; }
}

public class UpcomingLoadDay
{
    public DateOnly Date { get; set; }
    public int LoadPercent { get; set; }
    public int CapacityMinutes { get; set; }
    public int BusyMinutes { get; set; }
    public int FreeMinutes { get; set; }
    public int UnscheduledTasks { get; set; }
    public bool IsToday { get; set; }
}

public class CategoryShareItem
{
    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = string.Empty;
    public int Count { get; set; }
    public int Percent { get; set; }
}

public class AnalyticsOverviewResponse
{
    public AnalyticsOverviewPeriod Period { get; set; } = new();
    public AnalyticsOverviewSummary Summary { get; set; } = new();
    public List<CompletionDayItem> CompletionByDay { get; set; } = new();
    public List<UpcomingLoadDay> UpcomingLoad { get; set; } = new();
    public List<CategoryShareItem> Categories { get; set; } = new();
}
