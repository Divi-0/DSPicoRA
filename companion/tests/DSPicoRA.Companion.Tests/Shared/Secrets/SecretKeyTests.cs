using DSPicoRA.Companion.Shared.Secrets;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Tests.Shared.Secrets;

/// <summary>Which stored login a host and a username name, and the names the OS stores show for it.</summary>
public class SecretKeyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("retroachievements.org")]
    [InlineData("https://RetroAchievements.org/")]
    public void GivenNoHostOverrideOrTheRealSite_WhenMakingTheKey_ThenItIsTheRealSitesKey(string? host)
    {
        // Arrange: the host as the settings have it

        // Act
        var key = new SecretKey(host, "tester");

        // Assert
        key.Host.ShouldBe(SecretKey.DefaultHost);
    }

    [Fact]
    public void GivenAnotherHost_WhenMakingTheKey_ThenItIsNotTheRealSitesKey()
    {
        // Arrange
        const string testServer = "http://localhost:5050";

        // Act
        var key = new SecretKey(testServer, "tester");

        // Assert
        key.Host.ShouldBe("http://localhost:5050");
        key.ShouldNotBe(new SecretKey(null, "tester"));
    }

    [Fact]
    public void GivenTheUsernameInAnotherCase_WhenMakingTheKey_ThenItIsTheSameLogin()
    {
        // Arrange
        var key = new SecretKey(null, "Tester");

        // Act
        var other = new SecretKey(null, " tester ");

        // Assert
        other.ShouldBe(key);
    }

    [Fact]
    public void GivenAKey_WhenNamingItsCredentialManagerEntry_ThenTheTargetCarriesTheAppHostAndUser()
    {
        // Arrange
        var key = new SecretKey(null, "Tester");

        // Act
        string target = key.CredentialTarget;

        // Assert
        target.ShouldBe("DSPicoRA:retroachievements.org:tester");
    }

    [Fact]
    public void GivenAKey_WhenNamingItsKeychainItem_ThenTheServiceCarriesTheAppAndHost()
    {
        // Arrange
        var key = new SecretKey("http://localhost:5050", "tester");

        // Act
        string service = key.KeychainService;

        // Assert
        service.ShouldBe("DSPicoRA:http://localhost:5050");
    }

    [Fact]
    public void GivenThisOs_WhenPickingTheStore_ThenItIsThisOsStore()
    {
        // Arrange
        Type expected = OperatingSystem.IsWindows() ? typeof(WindowsCredentialStore)
            : OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD() ? typeof(LibSecretStore)
            : OperatingSystem.IsMacOS() ? typeof(KeychainStore)
            : typeof(NoSecretStore);

        // Act
        var store = SecretStore.ForCurrentOs(Substitute.For<ILoggerFactory>());

        // Assert
        store.ShouldBeOfType(expected);
    }
}
