using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskMind.Application.Common.Interfaces;
using TaskMind.Application.Features.Planner.Abstractions;
using TaskMind.Application.Features.Planner.Assistant;
using TaskMind.Application.Features.Planner.Models;
using TaskMind.Application.Features.Planner.Services;
using TaskMind.Infrastructure.AI;
using TaskMind.Infrastructure.Configuration;
using TaskMind.Infrastructure.Persistence;
using TaskMind.Infrastructure.Repositories;
using TaskMind.Infrastructure.Services;

namespace TaskMind.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Database
        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseNpgsql(
                configuration.GetConnectionString("DefaultConnection"),
                b => b.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName)));

        // Configuration
        var tokenSettings = new TokenSettings
        {
            RefreshTokenExpirationDays = int.Parse(configuration["RefreshToken:ExpirationDays"] ?? "7"),
            RefreshTokenRememberMeExpirationDays = int.Parse(configuration["RefreshToken:RememberMeExpirationDays"] ?? "30")
        };
        services.AddSingleton<ITokenSettings>(tokenSettings);

        // Repositories
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ITaskRepository, TaskRepository>();
        services.AddScoped<ITagRepository, TagRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<ISubtaskRepository, SubtaskRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
        services.AddScoped<IEmailVerificationTokenRepository, EmailVerificationTokenRepository>();
        services.AddScoped<IAppearanceSettingsRepository, AppearanceSettingsRepository>();
        services.AddScoped<IPlannerRepository, PlannerRepository>();

        // Services
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IJwtService, JwtService>();
        services.AddScoped<IEmailService, EmailService>();
        services.AddScoped<IRequestContext, RequestContext>();

        // Planner
        services.AddSingleton(PlannerRules.Default);
        services.AddSingleton<DayPlanner>();
        services.AddScoped<IPlannerSnapshotProvider, PlannerSnapshotProvider>();
        services.AddSingleton<PlanValidator>();
        services.AddSingleton<IPlannerAiRequestCoalescer, PlannerAiRequestCoalescer>();
        services.AddScoped<PlannerAssistant>();
        services.AddSingleton<PlannerRateLimiter>();
        services.AddSingleton(TimeProvider.System);

        // AI
        var aiProvider = configuration["AI:Provider"]?.ToLowerInvariant() ?? "mock";
        if (aiProvider == "gemini")
        {
            services.Configure<GeminiSettings>(options =>
            {
                options.ApiKey = configuration["AI:Gemini:ApiKey"];
                options.Model = configuration["AI:Gemini:Model"];
                options.TaskBreakdownModel = configuration["AI:Gemini:TaskBreakdownModel"];
                options.ChatModel = configuration["AI:Gemini:ChatModel"];
                options.Temperature = double.TryParse(configuration["AI:Gemini:Temperature"], out var temp) ? temp : 0.3;
                options.MaxOutputTokens = int.TryParse(configuration["AI:Gemini:MaxOutputTokens"], out var max) ? max : 2048;
                options.TimeoutSeconds = int.TryParse(configuration["AI:Gemini:TimeoutSeconds"], out var timeout) ? timeout : 30;
            });
            services.AddHttpClient<GeminiAiClient>();
            services.AddHttpClient<IAiClient, DeepSeekFallbackAiClient>(client => client.Timeout = TimeSpan.FromSeconds(60));
        }
        else
        {
            services.AddSingleton<IAiClient, MockAiClient>();
        }

        return services;
    }
}

