using System.IO.Abstractions;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Logging;
using DSPicoRA.Companion.Shared.Rcheevos;
using DSPicoRA.Companion.Shared.Secrets;
using DSPicoRA.Companion.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace DSPicoRA.Companion;

/// <summary>
/// The companion's services: the app, the integration tests and other hosts that reference this project build theirs
/// from here (a host without a COM port, like the tests, then swaps in its own engine). The shell's view model composes the features' view models itself.
/// </summary>
public static class CompanionServices
{
    public static IServiceCollection AddCompanion(this IServiceCollection services, CompanionSettings settings)
    {
        services.AddSingleton(settings);

        // logging: ILogger<T> everywhere, through Serilog into the log feed (the Logs page) and, in the app, this run's
        // log file (AddSessionLogFile)
        services.AddSingleton<LogFeed>();
        services.AddSingleton<ILogFeed>(sp => sp.GetRequiredService<LogFeed>());
        services.AddLogging(logging => logging
            .SetMinimumLevel(LogLevel.Debug)
            // the HTTP client factory logs each request and its URL; RetroAchievements' answers are logged by the app
            .AddFilter("System.Net.Http", LogLevel.Warning)
            .AddFilter("Microsoft", LogLevel.Warning));
        services.AddSingleton<ILoggerProvider>(sp => new SerilogLoggerProvider(CreateSerilog(sp), dispose: true));

        // RetroAchievements: one User-Agent for the API and the media server
        services.AddSingleton<RaUserAgent>();
        services.AddTransient<RaUserAgentHandler>();
        services.AddHttpClient<IRaApiClient, RaApiClient>(http => http.Timeout = TimeSpan.FromSeconds(30))
            .ForAppLifetimeConsumers();
        services.AddHttpClient<IRaMediaClient, RaMediaClient>(http => http.Timeout = TimeSpan.FromSeconds(20))
            .ForAppLifetimeConsumers();
        services.AddSingleton<IFileSystem, FileSystem>(); // tests register a MockFileSystem after this (the last one wins)
        services.AddSingleton<IBadgeCache, BadgeCache>();
        // "Keep me logged in": the OS credential store (tests register their own after this)
        services.AddSingleton(sp => SecretStore.ForCurrentOs(sp.GetRequiredService<ILoggerFactory>()));

        services.AddSingleton<CompanionEngine>();
        services.AddSingleton<NotificationSound>();
        services.AddSingleton<MainWindowViewModel>();
        return services;
    }

    /// <summary>The log also goes to a file of its own for this run (<see cref="SessionLogFile"/>), for bug reports. The
    /// app adds it; the tests and other hosts don't.</summary>
    public static IServiceCollection AddSessionLogFile(this IServiceCollection services) =>
        services.AddSingleton(new SessionLogFile(SessionLogFile.DefaultDirectory, DateTime.Now));

    private static Serilog.Core.Logger CreateSerilog(IServiceProvider services)
    {
        var config = new LoggerConfiguration()
            .MinimumLevel.Verbose() // Microsoft.Extensions.Logging's filters above decide
            .WriteTo.Sink(services.GetRequiredService<LogFeed>());
        if (services.GetService<SessionLogFile>() is { } file)
            config.WriteTo.File(file.Path,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}");
        return config.CreateLogger();
    }

    /// <summary>
    /// The engine and the badge cache are singletons and keep their typed client for the whole run, so the factory never
    /// gets to rotate its handler: the handler renews its pooled connections itself (DNS changes) and lives as long.
    /// </summary>
    private static IHttpClientBuilder ForAppLifetimeConsumers(this IHttpClientBuilder builder) => builder
        .UseSocketsHttpHandler((handler, _) => handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5))
        .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
        .AddHttpMessageHandler<RaUserAgentHandler>();
}
