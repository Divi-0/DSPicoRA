namespace DSPicoRA.Companion.Shared.Secrets;

/// <summary>
/// The OS credential store ("Keep me logged in"): Windows Credential Manager, the Secret Service on Linux (GNOME Keyring,
/// KWallet, KeePassXC) or the macOS Keychain. It holds the RetroAchievements login token, never the password, and nothing
/// we write to a file ever does. No method throws: a failure returns null or false and goes to <see cref="Log"/>, without
/// the secret. Calls can block (an unlock prompt from the desktop), so callers run them off the UI and engine threads.
/// </summary>
public interface ISecretStore
{
    /// <summary>Null when the store works; otherwise a short reason for the UI ("No keyring service found"). The first
    /// read may ask the OS (Linux probes the Secret Service), so read it off the UI thread too.</summary>
    string? UnavailableReason { get; }

    /// <summary>Where the login goes, for the UI: "Windows Credential Manager", "your keyring", "the macOS Keychain".</summary>
    string StoreName { get; }

    /// <summary>The stored secret, or null: none stored, or the store failed (logged).</summary>
    string? Read(SecretKey key);

    /// <summary>Stores <paramref name="secret"/> under <paramref name="key"/>, replacing what was there. False when it failed (logged).</summary>
    bool Write(SecretKey key, string secret);

    /// <summary>Removes the entry, if there is one. False when the store failed and the entry may still be there (logged);
    /// true when it is gone, or there was none.</summary>
    bool Delete(SecretKey key);

    /// <summary>What went wrong, for the app's log. Never carries a secret.</summary>
    event Action<string>? Log;
}

/// <summary>
/// One stored login: the RetroAchievements host and the username. A token for one host is never sent to another (tests and
/// a host override in the settings talk to other servers).
/// </summary>
public readonly record struct SecretKey
{
    public const string DefaultHost = "retroachievements.org";

    /// <param name="host">The settings' host override; null or empty means <see cref="DefaultHost"/>.</param>
    public SecretKey(string? host, string username)
    {
        Host = NormalizeHost(host);
        // RetroAchievements usernames don't depend on case: "player1" and "Player1" are one login
        Username = username.Trim().ToLowerInvariant();
    }

    public string Host { get; }
    public string Username { get; }

    /// <summary>The Windows Credential Manager target and the Keychain service carry this prefix.</summary>
    public const string Prefix = "DSPicoRA";

    /// <summary>The Windows Credential Manager entry's target name, as Credential Manager lists it.</summary>
    public string CredentialTarget => $"{Prefix}:{Host}:{Username}";

    /// <summary>The macOS Keychain item's service name (its account is <see cref="Username"/>).</summary>
    public string KeychainService => $"{Prefix}:{Host}";

    /// <summary>Lower case, without a scheme or a trailing slash: "https://RetroAchievements.org/" is "retroachievements.org".</summary>
    private static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return DefaultHost;
        string h = host.Trim().ToLowerInvariant();
        if (h.StartsWith("https://", StringComparison.Ordinal))
            h = h["https://".Length..];
        // http stays visible: a plain-HTTP test server is another host than the real site
        return h.TrimEnd('/');
    }

    public override string ToString() => $"{Host}:{Username}";
}
