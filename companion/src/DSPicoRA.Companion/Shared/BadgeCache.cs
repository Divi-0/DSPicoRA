using System.Collections.Concurrent;
using System.IO.Abstractions;
using Avalonia.Media.Imaging;
using DSPicoRA.Companion.Shared.Http;

namespace DSPicoRA.Companion.Shared;

/// <summary>
/// Achievement and game badges from media.retroachievements.org, cached in memory and on disk. One per app (a singleton
/// in <see cref="CompanionServices"/>): the memory cache and the download limit are shared by every view.
/// </summary>
public sealed class BadgeCache : IBadgeCache
{
    private readonly IRaMediaClient _media;
    private readonly IFileSystem _fileSystem;
    private readonly string _dir;
    private readonly ConcurrentDictionary<string, Task<Bitmap?>> _memory = new();

    // a new set asks for every row's badge at once: a few downloads at a time is kinder to the RA media server
    private readonly SemaphoreSlim _downloads = new(4);

    /// <param name="fileSystem">The disk cache's file system: the real one, or a MockFileSystem in tests.</param>
    public BadgeCache(IRaMediaClient media, IFileSystem fileSystem)
    {
        _media = media;
        _fileSystem = fileSystem;
        _dir = fileSystem.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPicoRA", "badges");
    }

    /// <summary>
    /// The badge for a URL. Disk, network and PNG decoding all run on the thread pool, never on the caller's (UI) thread:
    /// a 100-achievement set would otherwise decode 100 badges between two frames, and the first request's proxy lookup
    /// can block for seconds.
    /// </summary>
    public Task<Bitmap?> GetAsync(string? url) =>
        string.IsNullOrEmpty(url) ? Task.FromResult<Bitmap?>(null) : _memory.GetOrAdd(url, u => Task.Run(() => LoadAsync(u)));

    private async Task<Bitmap?> LoadAsync(string url)
    {
        try
        {
            var fs = _fileSystem;
            string file = fs.Path.Combine(_dir, Uri.EscapeDataString(new Uri(url).AbsolutePath.TrimStart('/')));
            byte[] bytes;
            if (fs.File.Exists(file))
                bytes = await fs.File.ReadAllBytesAsync(file);
            else
            {
                await _downloads.WaitAsync();
                try
                {
                    bytes = await _media.GetBytesAsync(url);
                }
                finally { _downloads.Release(); }
                fs.Directory.CreateDirectory(_dir);
                await fs.File.WriteAllBytesAsync(file, bytes);
            }
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }
}
