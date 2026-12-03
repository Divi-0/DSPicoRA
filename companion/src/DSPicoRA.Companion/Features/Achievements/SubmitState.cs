namespace DSPicoRA.Companion.Features.Achievements;

/// <summary>Where an unlock earned this session stands with RetroAchievements. Only RA's answer makes it count.</summary>
public enum SubmitState
{
    /// <summary>Not unlocked this session (an older unlock, or still locked).</summary>
    None,
    Sending,
    /// <summary>The server can't be reached; rc_client sends it when it can.</summary>
    Waiting,
    Accepted,
    Rejected,
}

public static class SubmitWording
{
    public static string Text(SubmitState state, string? reason) => state switch
    {
        SubmitState.Sending => "Sending to RetroAchievements…",
        SubmitState.Waiting => "Waiting for RetroAchievements, sent when it's reachable",
        SubmitState.Accepted => "Accepted by RetroAchievements",
        SubmitState.Rejected => string.IsNullOrWhiteSpace(reason)
            ? "Not accepted by RetroAchievements"
            : $"Not accepted by RetroAchievements: {reason}",
        _ => "",
    };

    public static bool IsPending(SubmitState state) => state is SubmitState.Sending or SubmitState.Waiting;
}
