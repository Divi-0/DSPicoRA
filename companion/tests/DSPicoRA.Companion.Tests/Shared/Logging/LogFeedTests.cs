using System.IO.Abstractions.TestingHelpers;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Logging;
using DSPicoRA.Companion.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Tests.Shared.Logging;

/// <summary>The app's ILoggers as <see cref="CompanionServices.AddCompanion"/> wires them: through Serilog into the
/// log feed that fills the Logs page.</summary>
public class LogFeedTests : IDisposable
{
    private static readonly string SettingsPath = MockUnixSupport.Path(@"C:\DSPicoRA\settings.json");

    private readonly ServiceProvider _provider;
    private readonly List<string> _lines = [];

    public LogFeedTests()
    {
        var services = new ServiceCollection();
        services.AddCompanion(CompanionSettings.Load(SettingsPath, new MockFileSystem()));
        services.AddHttpClient<IRaApiClient, RaApiClient>().ConfigurePrimaryHttpMessageHandler(() => new RecordingHandler());
        _provider = services.BuildServiceProvider();
        _provider.GetRequiredService<ILogFeed>().LineWritten += (_, line) => _lines.Add(line);
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public void GivenTheCompanionServices_WhenAServiceLogs_ThenTheFeedGetsTheTimeAndTheMessage()
    {
        // Arrange
        var logger = _provider.GetRequiredService<ILogger<LogFeedTests>>();

        // Act
        logger.LogInformation("Connected to {Port}", "COM3");

        // Assert
        _lines.ShouldHaveSingleItem().ShouldMatch(@"^\d\d:\d\d:\d\d\.\d{3} Connected to COM3$");
    }

    [Theory]
    [InlineData(LogLevel.Debug)]
    [InlineData(LogLevel.Information)]
    [InlineData(LogLevel.Warning)]
    [InlineData(LogLevel.Error)]
    public void GivenTheCompanionServices_WhenAServiceLogsAtALevel_ThenTheFeedGetsTheLine(LogLevel level)
    {
        // Arrange
        var logger = _provider.GetRequiredService<ILogger<LogFeedTests>>();

        // Act
        logger.Log(level, "rc: a message");

        // Assert
        _lines.ShouldHaveSingleItem().ShouldEndWith(" rc: a message");
    }

    [Fact]
    public void GivenAnException_WhenItIsLogged_ThenTheFeedLineCarriesIt()
    {
        // Arrange
        var logger = _provider.GetRequiredService<ILogger<LogFeedTests>>();

        // Act
        logger.LogError(new InvalidOperationException("the port broke"), "Engine error");

        // Assert
        _lines.ShouldHaveSingleItem().ShouldContain("Engine error" + Environment.NewLine +
                                                    "System.InvalidOperationException: the port broke");
    }

    [Fact]
    public async Task GivenTheCompanionServices_WhenTheApiClientSendsARequest_ThenTheHttpClientFactoryLogsNothing()
    {
        // Arrange
        var api = _provider.GetRequiredService<IRaApiClient>();

        // Act
        await api.SendAsync("https://ra.invalid/dorequest.php", "r=login2", ct: TestContext.Current.CancellationToken);

        // Assert
        _lines.ShouldBeEmpty();
    }
}
