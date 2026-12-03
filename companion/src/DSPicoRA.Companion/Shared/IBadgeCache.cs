using Avalonia.Media.Imaging;

namespace DSPicoRA.Companion.Shared;

/// <summary>Achievement and game badges and user pictures, by URL.</summary>
public interface IBadgeCache
{
    /// <summary>The picture at <paramref name="url"/>; null without a URL or when it can't be had.</summary>
    Task<Bitmap?> GetAsync(string? url);
}
