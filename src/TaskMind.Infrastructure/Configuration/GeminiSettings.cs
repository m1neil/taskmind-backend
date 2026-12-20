namespace TaskMind.Infrastructure.Configuration;

public sealed class GeminiSettings
{
    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    public string? TaskBreakdownModel { get; set; }
    public string? ChatModel { get; set; }
    public string? SystemPrompt { get; set; }
    public double Temperature { get; set; } = 0.3;
    public int MaxOutputTokens { get; set; } = 2048;
    public int TimeoutSeconds { get; set; } = 30;
}
