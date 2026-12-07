using System.IO.Abstractions;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Rcheevos;
using DSPicoRA.Companion.Shared.Secrets;
using DSPicoRA.Companion.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace DSPicoRA.Companion;

/// <summary>
/// The companion's services: the app, the CLI and the integration tests build theirs from here (the tests and the CLI
/// then swap in their own engine). The shell's view model composes the features' view models itself.
/// </summary>
public static class CompanionServices
{
    public static IServiceCollection AddCompanion(this IServiceCollection services, CompanionSettings settings)
    {
        services.AddSingleton(settings);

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
        services.AddSingleton(_ => SecretStore.ForCurrentOs());

        services.AddSingleton<CompanionEngine>();
        services.AddSingleton<NotificationSound>();
        services.AddSingleton<MainWindowViewModel>();
        return services;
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
