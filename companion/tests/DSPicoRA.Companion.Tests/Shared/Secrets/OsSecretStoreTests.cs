using DSPicoRA.Companion.Shared.Secrets;

namespace DSPicoRA.Companion.Tests.Shared.Secrets;

/// <summary>
/// The real credential store of the OS the tests run on (Credential Manager, the Secret Service, the Keychain): checks the
/// native calls' marshalling there. Each test uses its own test-only entry under a host no login ever uses, removes it
/// again, and is skipped where the store can't be used (a Linux box without a Secret Service, say).
/// </summary>
public class OsSecretStoreTests : IDisposable
{
    private readonly ISecretStore _store;
    private readonly SecretKey _key;

    public OsSecretStoreTests()
    {
        _store = SecretStore.ForCurrentOs();
        _key = new SecretKey("DSPicoRA-test.invalid", $"unit-{Guid.NewGuid():N}");
        Assert.SkipUnless(_store.UnavailableReason == null, $"No credential store here: {_store.UnavailableReason}");
    }

    public void Dispose() => _store.Delete(_key);

    [Fact]
    public void GivenAnEntryWasWritten_WhenReadingIt_ThenTheSameSecretComesBack()
    {
        // Arrange
        _store.Write(_key, "tok-ü-123").ShouldBeTrue();

        // Act
        string? secret = _store.Read(_key);

        // Assert
        secret.ShouldBe("tok-ü-123");
    }

    [Fact]
    public void GivenAnEntry_WhenWritingItAgain_ThenTheNewSecretReplacesTheOld()
    {
        // Arrange
        _store.Write(_key, "first").ShouldBeTrue();

        // Act
        bool written = _store.Write(_key, "second");

        // Assert
        written.ShouldBeTrue();
        _store.Read(_key).ShouldBe("second");
    }

    [Fact]
    public void GivenAnEntry_WhenDeletingIt_ThenNothingIsStoredAnyMore()
    {
        // Arrange
        _store.Write(_key, "gone-soon").ShouldBeTrue();

        // Act
        bool deleted = _store.Delete(_key);

        // Assert
        deleted.ShouldBeTrue();
        _store.Read(_key).ShouldBeNull();
    }

    [Fact]
    public void GivenNoEntry_WhenReadingIt_ThenItIsNullAndNothingIsLogged()
    {
        // Arrange
        var log = new List<string>();
        _store.Log += log.Add;

        // Act
        string? secret = _store.Read(_key);

        // Assert
        secret.ShouldBeNull();
        log.ShouldBeEmpty();
    }

    [Fact]
    public void GivenNoEntry_WhenDeletingIt_ThenItSucceedsAndNothingIsLogged()
    {
        // Arrange
        var log = new List<string>();
        _store.Log += log.Add;

        // Act
        bool deleted = _store.Delete(_key);

        // Assert
        deleted.ShouldBeTrue();
        log.ShouldBeEmpty();
    }
}
