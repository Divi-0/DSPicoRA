using Avalonia.Media.Imaging;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Notifications;

public enum ToastKind { Unlock, UnlockRejected, Leaderboard, LeaderboardFailed, Game, Notice }

/// <summary>One popup: title (which thing), the event line under it (what happened), optional body.</summary>
/// <param name="UnlockId">The unlock it is about (0: none): a later <see cref="Notifier.Update"/> for the same unlock
/// changes this popup while it is open.</param>
/// <param name="Sticky">Stays until clicked, instead of going after a few seconds.</param>
/// <param name="ActionText">A link under the body that does <paramref name="Action"/> and closes the popup.</param>
public sealed record ToastModel(ToastKind Kind, string Event, string Title, string? Body, Bitmap? Badge, uint UnlockId = 0,
    bool Sticky = false, string? ActionText = null, Action? Action = null);

/// <summary>How the features get the player's attention: popups (shown by the main window) and the notification sound.</summary>
public sealed class Notifier
{
    private readonly NotificationSound _sound;
    private readonly CompanionSettings _settings;

    public Notifier(NotificationSound sound, CompanionSettings settings)
    {
        _sound = sound;
        _settings = settings;
    }

    /// <summary>Raised on the UI thread for events worth a popup (unlocks, leaderboards, game start).</summary>
    public event Action<ToastModel>? ToastRequested;

    public void Toast(ToastModel toast) => ToastRequested?.Invoke(toast);

    /// <summary>Raised on the UI thread when an unlock's popup has news (RetroAchievements' answer): the open popup of
    /// that unlock changes; a sticky one opens again if it already went.</summary>
    public event Action<ToastModel>? ToastUpdated;

    public void Update(ToastModel toast) => ToastUpdated?.Invoke(toast);

    /// <summary>The event's sound, when sounds are on (Settings).</summary>
    public void Play(RcEventType type)
    {
        if (_settings.PlaySound)
            _sound.Play(type);
    }
}
