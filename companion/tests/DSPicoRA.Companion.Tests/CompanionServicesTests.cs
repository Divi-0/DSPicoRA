using System.IO.Abstractions.TestingHelpers;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Rcheevos;
using DSPicoRA.Companion.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace DSPicoRA.Companion.Tests;

/// <summary>The app's service registrations (<see cref="CompanionServices.AddCompanion"/>), without a window or a DS.</summary>
public class CompanionServicesTests
{
    private static readonly string SettingsPath = MockUnixSupport.Path(@"C:\DSPicoRA\settings.json");

    private readonly ServiceCollection _services;
    // the network under both typed clients: their requests end here instead of at RA
    private readonly RecordingHandler _network;

    public CompanionServicesTests()
    {
        _network = new RecordingHandler();
        _services = new ServiceCollection();
        _services.AddCompanion(CompanionSettings.Load(SettingsPath, new MockFileSystem()));
        _services.AddHttpClient<IRaApiClient, RaApiClient>().ConfigurePrimaryHttpMessageHandler(() => _network);
        _services.AddHttpClient<IRaMediaClient, RaMediaClient>().ConfigurePrimaryHttpMessageHandler(() => _network);
    }

    [Fact]
    public void GivenTheCompanionServices_WhenBuildingTheProvider_ThenEveryServiceCanBeCreated()
    {
        // Arrange: the services (constructor)

        // Act
        var build = () => _services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true }).Dispose();

        // Assert
        build.ShouldNotThrow();
    }

    [Fact]
    public void GivenTheCompanionServices_WhenAskingForTheBadgeCacheTwice_ThenTheAppHasOne()
    {
        // Arrange
        using var provider = _services.BuildServiceProvider();

        // Act
        var first = provider.GetRequiredService<IBadgeCache>();

        // Assert
        provider.GetRequiredService<IBadgeCache>().ShouldBeSameAs(first);
    }

    [Fact]
    public async Task GivenAStubReportedItsVersion_WhenTheApiClientSendsARequest_ThenItCarriesTheAppsUserAgent()
    {
        // Arrange
        using var provider = _services.BuildServiceProvider();
        var userAgent = provider.GetRequiredService<RaUserAgent>();
        userAgent.SetStubVersion("0.1.0");
        var api = provider.GetRequiredService<IRaApiClient>();

        // Act
        var answer = await api.SendAsync("https://ra.invalid/dorequest.php", "r=login2",
            ct: TestContext.Current.CancellationToken);

        // Assert
        answer.Status.ShouldBe(200);
        _network.UserAgents.ShouldHaveSingleItem().ShouldBe(userAgent.Current);
    }

    [Fact]
    public async Task GivenTheCompanionServices_WhenTheMediaClientFetchesABadge_ThenItCarriesTheAppsUserAgent()
    {
        // Arrange
        using var provider = _services.BuildServiceProvider();
        var media = provider.GetRequiredService<IRaMediaClient>();

        // Act
        await media.GetBytesAsync("https://media.ra.invalid/Badge/1.png", TestContext.Current.CancellationToken);

        // Assert
        _network.UserAgents.ShouldHaveSingleItem().ShouldBe(provider.GetRequiredService<RaUserAgent>().Current);
    }
}
