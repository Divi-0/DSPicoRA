using System.Buffers.Binary;
using System.IO.Abstractions.TestingHelpers;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Tests;

/// <summary>Compliance hygiene: no login token on disk, one User-Agent everywhere.</summary>
public class SettingsAndIdentityTests
{
    // MockUnixSupport turns the Windows path into /Users/... where the tests run on Linux or macOS
    private static readonly string SettingsPath = MockUnixSupport.Path(@"C:\Users\tester\AppData\Roaming\DSPicoRA\settings.json");

    // xunit builds the class for every test: each test gets its own empty file system
    private readonly MockFileSystem _fileSystem;

    public SettingsAndIdentityTests()
    {
        _fileSystem = new MockFileSystem();
    }

    [Fact]
    public void GivenASettingsFileFromAnOlderVersion_WhenLoadingIt_ThenTheTokenIsGoneAndEverythingElseSurvives()
    {
        // Arrange
        _fileSystem.AddFile(SettingsPath,
            new MockFileData("""{"Username":"tester","Token":"secret-token","PlaySound":false,"PortName":"COM7"}"""));

        // Act
        var settings = CompanionSettings.Load(SettingsPath, _fileSystem);

        // Assert
        string text = _fileSystem.File.ReadAllText(SettingsPath);
        text.ShouldNotContain("secret-token");
        text.ShouldNotContain("Token");
        settings.Username.ShouldBe("tester");
        settings.PlaySound.ShouldBeFalse();
        settings.PortName.ShouldBe("COM7");
    }

    [Fact]
    public void GivenNoSettingsFile_WhenSavingAUsername_ThenTheFileHasNoTokenAndNoTempFileIsLeft()
    {
        // Arrange
        var settings = CompanionSettings.Load(SettingsPath, _fileSystem);
        settings.Username = "tester";

        // Act
        settings.Save();

        // Assert
        string text = _fileSystem.File.ReadAllText(SettingsPath);
        text.ShouldContain("tester");
        text.ShouldNotContain("Token");
        _fileSystem.File.Exists(SettingsPath + ".tmp").ShouldBeFalse();
    }

    [Fact]
    public void GivenANewClient_WhenReadingItsUserAgent_ThenItIsTheClientsOwnEndingWithRcheevosClause()
    {
        // Arrange
        using var rc = new RcClient(_ => { }, Substitute.For<IRaApiClient>(), new RaUserAgent(), new ShadowMemory(), new MockFileSystem(),
            Substitute.For<ILogger<RcClient>>());

        // Act
        string userAgent = rc.UserAgent;

        // Assert
        userAgent.ShouldBe(RcClient.ClientUserAgent);
        userAgent.ShouldEndWith(" " + rc.NativeUserAgentClause());
        // no OS part
        userAgent.ShouldMatch(@"^DSPicoRA/\d+\.\d+\.\d+ rcheevos/\d+(\.\d+)+$");
    }

    [Fact]
    public void GivenAClient_WhenAGamesStubReportsItsVersion_ThenTheUserAgentCarriesItAsTheCorePart()
    {
        // Arrange
        using var rc = new RcClient(_ => { }, Substitute.For<IRaApiClient>(), new RaUserAgent(), new ShadowMemory(), new MockFileSystem(),
            Substitute.For<ILogger<RcClient>>());

        // Act
        rc.SetStubVersion("0.1.0");

        // Assert: the DS-side build goes before rcheevos' clause
        rc.UserAgent.ShouldMatch(@"^DSPicoRA/\d+\.\d+\.\d+ dspicora-stub/0\.1\.0 rcheevos/\d+(\.\d+)+$");
        rc.UserAgent.ShouldEndWith(" " + rc.NativeUserAgentClause());
    }

    [Fact]
    public void GivenAClientWithAStubVersion_WhenAnOlderStubWithoutAVersionFollows_ThenTheUserAgentIsTheClientsOwnAgain()
    {
        // Arrange
        using var rc = new RcClient(_ => { }, Substitute.For<IRaApiClient>(), new RaUserAgent(), new ShadowMemory(), new MockFileSystem(),
            Substitute.For<ILogger<RcClient>>());
        rc.SetStubVersion("0.1.0");

        // Act
        rc.SetStubVersion(null);

        // Assert
        rc.UserAgent.ShouldBe(RcClient.ClientUserAgent);
    }

    [Fact]
    public void GivenAnInfoBlockFromAnOlderStub_WhenDecodingIt_ThenThereIsNoStubVersion()
    {
        // Arrange: the version word was reserved, zero
        var payload = InfoPayload();

        // Act
        var info = InfoBlock.Decode(payload);

        // Assert
        info.ShouldNotBeNull().StubVersionText.ShouldBeNull();
    }

    [Fact]
    public void GivenAnInfoBlockWithAStubVersion_WhenDecodingIt_ThenTheVersionReadsAsMajorMinorPatch()
    {
        // Arrange
        var payload = InfoPayload();
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(RaProtocol.InfoStubVersionOffset), 0x01020A);

        // Act
        var info = InfoBlock.Decode(payload);

        // Assert
        info.ShouldNotBeNull().StubVersionText.ShouldBe("1.2.10");
    }

    private static byte[] InfoPayload()
    {
        var payload = new byte[RaProtocol.InfoSize];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, RaProtocol.InfoMagic);
        return payload;
    }
}
