namespace DSPicoRA.Companion.Shared;

/// <summary>Small wording helpers the features' texts share.</summary>
public static class Wording
{
    /// <summary>"1 point", "2 points".</summary>
    public static string Plural(uint n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";
}
