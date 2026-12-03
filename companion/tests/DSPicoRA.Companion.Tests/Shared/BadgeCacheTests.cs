using System.IO.Abstractions.TestingHelpers;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Http;

namespace DSPicoRA.Companion.Tests.Shared;

/// <summary>
/// The badge cache's disk side, on a <see cref="MockFileSystem"/>. Without Avalonia's platform the PNG can't be decoded
/// (the bitmap comes back null), so these check what lands on disk and what goes to the media server.
/// </summary>
public class BadgeCacheTests
{
    private const string Url = "https://media.retroachievements.org/Badge/1.png";

    // where the cache keeps Url: its path, escaped into one file name
    private static readonly string BadgeFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPicoRA", "badges", "Badge%2F1.png");

    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];

    private readonly MockFileSystem _fileSystem;
    private readonly IRaMediaClient _media;
    private readonly BadgeCache _cache;

    public BadgeCacheTests()
    {
        _fileSystem = new MockFileSystem();
        _media = Substitute.For<IRaMediaClient>();
        _media.GetBytesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Png);
        _cache = new BadgeCache(_media, _fileSystem);
    }

    [Fact]
    public async Task GivenABadgeThatIsNotOnDisk_WhenItIsAskedFor_ThenTheDownloadIsSavedToDisk()
    {
        // Arrange: an empty disk (constructor)

        // Act
        await _cache.GetAsync(Url);

        // Assert
        await _media.Received(1).GetBytesAsync(Url, Arg.Any<CancellationToken>());
        _fileSystem.File.ReadAllBytes(BadgeFile).ShouldBe(Png);
    }

    [Fact]
    public async Task GivenABadgeOnDisk_WhenItIsAskedFor_ThenItIsNotDownloadedAgain()
    {
        // Arrange
        _fileSystem.AddFile(BadgeFile, new MockFileData(Png));

        // Act
        await _cache.GetAsync(Url);

        // Assert
        await _media.DidNotReceive().GetBytesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task GivenNoUrl_WhenABadgeIsAskedFor_ThenThereIsNoneAndNothingIsDownloaded(string? url)
    {
        // Arrange: an empty disk (constructor)

        // Act
        var badge = await _cache.GetAsync(url);

        // Assert
        badge.ShouldBeNull();
        await _media.DidNotReceive().GetBytesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        _fileSystem.AllFiles.ShouldBeEmpty();
    }
}
