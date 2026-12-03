using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.NowPlaying;

/// <summary>
/// An achievement earned on the DS this session and what RetroAchievements made of it. Each unlock keeps its own answer,
/// so a second unlock right after the first can't hide whether the first one counted.
/// </summary>
public sealed partial class SessionUnlockViewModel : ViewModelBase
{
    public uint Id { get; }
    public string Title { get; }
    public string Description { get; }
    public uint Points { get; }
    /// <summary>The mode it was earned in, for the toast ("Unlocked · 10 points · Casual").</summary>
    public string ModeName { get; }
    public DateTime At { get; }
    public string TimeText => At.ToString("HH:mm");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending), nameof(IsAccepted), nameof(IsRejected), nameof(StatusText))]
    private SubmitState _state;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _reason;

    public bool IsPending => SubmitWording.IsPending(State);
    public bool IsAccepted => State == SubmitState.Accepted;
    public bool IsRejected => State == SubmitState.Rejected;
    public string StatusText => SubmitWording.Text(State, Reason);
    public string PointsText => Wording.Plural(Points, "point");

    public SessionUnlockViewModel(uint id, string title, string description, uint points, string modeName, DateTime at,
        SubmitState state)
    {
        Id = id;
        Title = title;
        Description = description;
        Points = points;
        ModeName = modeName;
        At = at;
        _state = state;
    }
}
