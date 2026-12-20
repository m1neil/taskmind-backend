using TaskMind.API;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Конфигурация портов для Docker
var port = Environment.GetEnvironmentVariable("PORT") ?? "5062";
var host = Environment.GetEnvironmentVariable("HOST") ?? "0.0.0.0";

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(int.Parse(port));
});

// Логирование конфигурации
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

if (builder.Environment.IsProduction())
{
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
}

// Создаем Startup и регистрируем сервисы
var startup = new Startup(builder.Configuration, builder.Environment);
startup.ConfigureServices(builder.Services);

var app = builder.Build();

// Конфигурируем middleware
startup.Configure(app);

// Apply database migrations automatically on startup
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<TaskMind.Infrastructure.Persistence.ApplicationDbContext>();
    var migrationLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        migrationLogger.LogInformation("Applying database migrations...");
        await dbContext.Database.MigrateAsync();
        migrationLogger.LogInformation("Database migrations applied successfully.");
    }
    catch (Exception ex)
    {
        migrationLogger.LogError(ex, "An error occurred while applying database migrations.");
        throw;
    }
}

// Логирование старта приложения
var logger = app.Services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("🚀 TaskMind API starting...");
logger.LogInformation("📍 Environment: {Environment}", app.Environment.EnvironmentName);
logger.LogInformation("🌐 Listening on: http://{Host}:{Port}", host, port);
logger.LogInformation("📚 Swagger UI: http://{Host}:{Port}/swagger", host, port);

app.Run();
