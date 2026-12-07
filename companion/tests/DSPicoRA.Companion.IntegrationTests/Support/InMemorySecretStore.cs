using System.Collections.Concurrent;
using DSPicoRA.Companion.Shared.Secrets;

namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>The OS credential store in memory: no test touches the real one. <see cref="UnavailableReason"/> set plays a
/// system without a store.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<SecretKey, string> _entries = new();
    private readonly string? _unavailableReason;

    public InMemorySecretStore(string? unavailableReason = null)
    {
        _unavailableReason = unavailableReason;
    }

    /// <summary>Asking whether the store works throws, as a native library that fails to load would.</summary>
    public bool ProbeThrows { get; init; }

    public string? UnavailableReason =>
        ProbeThrows ? throw new InvalidOperationException("test store: probe failed") : _unavailableReason;

    public string StoreName => "the test store";

    /// <summary>Writes fail from now on, as when the user closes the keyring's unlock prompt.</summary>
    public bool WritesFail { get; set; }

    /// <summary>Each write takes this long, as one that waits for the keyring's unlock prompt.</summary>
    public TimeSpan WriteDelay { get; set; }

    /// <summary>Deletes fail from now on and leave the entry, as when the user cancels the keyring's unlock prompt.</summary>
    public bool DeletesFail { get; set; }

    public IReadOnlyDictionary<SecretKey, string> Entries => _entries;

    /// <summary>The writes and deletes that have finished ("write", "delete"), in the order they finished.</summary>
    public ConcurrentQueue<string> Finished { get; } = new();

    public event Action<string>? Log;

    public string? Read(SecretKey key) => _unavailableReason == null && _entries.TryGetValue(key, out var s) ? s : null;

    public bool Write(SecretKey key, string secret)
    {
        if (WriteDelay > TimeSpan.Zero)
            Thread.Sleep(WriteDelay);
        try
        {
            if (_unavailableReason != null || WritesFail)
            {
                Log?.Invoke("test store: write refused");
                return false;
            }
            _entries[key] = secret;
            return true;
        }
        finally
        {
            Finished.Enqueue("write");
        }
    }

    public bool Delete(SecretKey key)
    {
        try
        {
            if (DeletesFail)
            {
                Log?.Invoke("test store: delete refused");
                return false;
            }
            _entries.TryRemove(key, out _);
            return true;
        }
        finally
        {
            Finished.Enqueue("delete");
        }
    }
}
