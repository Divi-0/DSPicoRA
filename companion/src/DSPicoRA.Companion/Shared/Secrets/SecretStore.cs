namespace DSPicoRA.Companion.Shared.Secrets;

/// <summary>Picks the OS's credential store, and the helpers its implementations share.</summary>
public static class SecretStore
{
    /// <summary>Windows Credential Manager, the Secret Service (libsecret) on Linux, the Keychain on macOS; nothing elsewhere.</summary>
    public static ISecretStore ForCurrentOs()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsCredentialStore();
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
            return new LibSecretStore();
        if (OperatingSystem.IsMacOS())
            return new KeychainStore();
        return new NoSecretStore();
    }

    /// <summary>An error text from the OS, with the secret taken out in case it carries it (never logged with it).</summary>
    internal static string Scrub(string? message, string? secret)
    {
        message ??= "unknown error";
        if (!string.IsNullOrEmpty(secret))
            message = message.Replace(secret, "[secret]", StringComparison.Ordinal);
        return message;
    }
}

/// <summary>An OS without a credential store we support: "Keep me logged in" isn't offered.</summary>
public sealed class NoSecretStore : ISecretStore
{
    /// <summary>The store's name when there is none to name.</summary>
    public const string Name = "the system's credential store";

    public string? UnavailableReason => "Not supported on this system";
    public string StoreName => Name;
    public string? Read(SecretKey key) => null;
    public bool Write(SecretKey key, string secret) => false;
    public bool Delete(SecretKey key) => true;

    public event Action<string>? Log
    {
        add { }
        remove { }
    }
}
