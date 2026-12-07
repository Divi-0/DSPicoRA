using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Shared.Secrets;

/// <summary>
/// The Secret Service on Linux (GNOME Keyring, KWallet, KeePassXC) through libsecret, in the default collection, schema
/// <c>DSPicoRA.Login</c> with the attributes <c>host</c> and <c>user</c>. libsecret and GLib are loaded at run time, not
/// linked, so a system without them gets <see cref="UnavailableReason"/> instead of a crash. Only libsecret's
/// non-variadic calls are used (P/Invoke can't call varargs): the attributes go in a GHashTable.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("freebsd")]
public sealed unsafe class LibSecretStore : ISecretStore
{
    private const string SchemaName = "DSPicoRA.Login";

    private readonly ILogger<LibSecretStore> _logger;
    private readonly Lock _lock = new();
    private bool _probed;
    private string? _unavailable;
    private Api? _api;

    public LibSecretStore(ILogger<LibSecretStore> logger)
    {
        _logger = logger;
    }

    public string StoreName => "your keyring";

    /// <summary>Loads libsecret and asks the Secret Service once (a lookup of a key that can't exist); a failure there
    /// (no service on the session bus, no session bus at all) makes the store unavailable. The window gets a short
    /// reason; the D-Bus error goes to the log.</summary>
    public string? UnavailableReason
    {
        get
        {
            lock (_lock)
            {
                if (_probed)
                    return _unavailable;
                _probed = true;
                _api = Api.Load(out _unavailable);
                if (_api != null && Lookup(new SecretKey("dspicora.invalid", "-"), out string? error) == null && error != null)
                {
                    _unavailable = "No keyring service found";
                    _api = null;
                    _logger.LogWarning("Keyring: {Error}", error);
                }
                return _unavailable;
            }
        }
    }

    public string? Read(SecretKey key)
    {
        if (UnavailableReason != null)
            return null;
        lock (_lock)
        {
            string? secret = Lookup(key, out string? error);
            if (error != null)
                _logger.LogWarning("Keyring: reading the saved login failed ({Error})", error);
            return secret;
        }
    }

    public bool Write(SecretKey key, string secret)
    {
        if (UnavailableReason != null)
            return false;
        lock (_lock)
        {
            var api = _api!;
            nint attributes = Attributes(key, out var strings);
            nint label = Marshal.StringToCoTaskMemUTF8(
                $"DSPicoRA (RetroAchievements {key.Username}" + (key.Host != SecretKey.DefaultHost ? $" on {key.Host})" : ")"));
            nint password = Marshal.StringToCoTaskMemUTF8(secret);
            try
            {
                GError* error = null;
                // collection null: the default collection. A locked keyring shows the desktop's unlock prompt here
                bool ok = api.Store(api.Schema, attributes, 0, label, password, 0, &error) != 0;
                if (!ok)
                    _logger.LogWarning("Keyring: saving the login failed ({Error})",
                        TakeError(api, error, secret) ?? "the keyring is locked or the prompt was closed");
                return ok;
            }
            finally
            {
                ZeroAndFree(password, secret.Length * 4);
                Marshal.FreeCoTaskMem(label);
                api.HashTableUnref(attributes);
                FreeAll(strings);
            }
        }
    }

    public bool Delete(SecretKey key)
    {
        // no Secret Service: nothing can have been stored through it
        if (UnavailableReason != null)
            return true;
        lock (_lock)
        {
            var api = _api!;
            nint attributes = Attributes(key, out var strings);
            try
            {
                GError* error = null;
                // false without an error: there was nothing to remove
                if (api.Clear(api.Schema, attributes, 0, &error) != 0 || error == null)
                    return true;
                _logger.LogWarning("Keyring: removing the saved login failed ({Error})", TakeError(api, error, null));
                return false;
            }
            finally
            {
                api.HashTableUnref(attributes);
                FreeAll(strings);
            }
        }
    }

    /// <summary>The secret, or null with <paramref name="error"/> set when the Secret Service failed (null when there's
    /// just nothing stored, or the user closed the unlock prompt).</summary>
    private string? Lookup(SecretKey key, out string? error)
    {
        var api = _api!;
        nint attributes = Attributes(key, out var strings);
        try
        {
            GError* gerror = null;
            byte* password = api.Lookup(api.Schema, attributes, 0, &gerror);
            if (password == null)
            {
                error = TakeError(api, gerror, null);
                return null;
            }
            error = null;
            string secret = Marshal.PtrToStringUTF8((nint)password) ?? "";
            api.PasswordFree(password); // libsecret wipes it
            return secret.Length > 0 ? secret : null;
        }
        finally
        {
            api.HashTableUnref(attributes);
            FreeAll(strings);
        }
    }

    /// <summary>A GHashTable of the key's two attributes; its strings stay allocated until <see cref="FreeAll"/>.</summary>
    private nint Attributes(SecretKey key, out nint[] strings)
    {
        var api = _api!;
        strings =
        [
            Marshal.StringToCoTaskMemUTF8("host"), Marshal.StringToCoTaskMemUTF8(key.Host),
            Marshal.StringToCoTaskMemUTF8("user"), Marshal.StringToCoTaskMemUTF8(key.Username),
        ];
        nint table = api.HashTableNew(api.StrHash, api.StrEqual);
        api.HashTableInsert(table, strings[0], strings[1]);
        api.HashTableInsert(table, strings[2], strings[3]);
        return table;
    }

    private static void FreeAll(nint[] strings)
    {
        foreach (var s in strings)
            Marshal.FreeCoTaskMem(s);
    }

    private static void ZeroAndFree(nint p, int maxBytes)
    {
        int n = 0;
        while (n < maxBytes && ((byte*)p)[n] != 0)
            n++;
        new Span<byte>((void*)p, n).Clear();
        Marshal.FreeCoTaskMem(p);
    }

    /// <summary>A GError's message (freed), with the secret taken out in case it carries it.</summary>
    private static string? TakeError(Api api, GError* error, string? secret)
    {
        if (error == null)
            return null;
        string? message = Marshal.PtrToStringUTF8((nint)error->Message);
        api.ErrorFree(error);
        return SecretStore.Scrub(message, secret);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GError
    {
        public uint Domain;
        public int Code;
        public byte* Message;
    }

    /// <summary>SecretSchemaAttribute.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SchemaAttribute
    {
        public nint Name;
        public int Type; // SECRET_SCHEMA_ATTRIBUTE_STRING = 0
    }

    [InlineArray(32)]
    private struct SchemaAttributes
    {
        private SchemaAttribute _first;
    }

    /// <summary>SecretSchema: its name, flags, up to 32 attributes ended by a null name, and reserved fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Schema
    {
        public nint Name;
        public int Flags; // SECRET_SCHEMA_NONE
        public SchemaAttributes Attributes;
        public int Reserved;
        public nint Reserved1, Reserved2, Reserved3, Reserved4, Reserved5, Reserved6, Reserved7;
    }

    /// <summary>libsecret's and GLib's functions, found at run time.</summary>
    private sealed class Api
    {
        public required Schema* Schema;
        public required delegate* unmanaged<Schema*, nint, nint, nint, nint, nint, GError**, int> Store;
        public required delegate* unmanaged<Schema*, nint, nint, GError**, byte*> Lookup;
        public required delegate* unmanaged<Schema*, nint, nint, GError**, int> Clear;
        public required delegate* unmanaged<byte*, void> PasswordFree;
        public required delegate* unmanaged<nint, nint, nint> HashTableNew;
        public required delegate* unmanaged<nint, nint, nint, int> HashTableInsert;
        public required delegate* unmanaged<nint, void> HashTableUnref;
        public required delegate* unmanaged<GError*, void> ErrorFree;
        public required nint StrHash, StrEqual;

        public static Api? Load(out string? unavailable)
        {
            if (!NativeLibrary.TryLoad("libsecret-1.so.0", out nint secret))
            {
                unavailable = "No keyring library (libsecret) found";
                return null;
            }
            if (!NativeLibrary.TryLoad("libglib-2.0.so.0", out nint glib))
            {
                unavailable = "No GLib library found";
                return null;
            }
            try
            {
                var schema = (Schema*)NativeMemory.AllocZeroed((nuint)sizeof(Schema)); // for the whole run
                schema->Name = Marshal.StringToCoTaskMemUTF8(SchemaName);
                schema->Attributes[0] = new SchemaAttribute { Name = Marshal.StringToCoTaskMemUTF8("host") };
                schema->Attributes[1] = new SchemaAttribute { Name = Marshal.StringToCoTaskMemUTF8("user") };
                var api = new Api
                {
                    Schema = schema,
                    Store = (delegate* unmanaged<Schema*, nint, nint, nint, nint, nint, GError**, int>)
                        NativeLibrary.GetExport(secret, "secret_password_storev_sync"),
                    Lookup = (delegate* unmanaged<Schema*, nint, nint, GError**, byte*>)
                        NativeLibrary.GetExport(secret, "secret_password_lookupv_sync"),
                    Clear = (delegate* unmanaged<Schema*, nint, nint, GError**, int>)
                        NativeLibrary.GetExport(secret, "secret_password_clearv_sync"),
                    PasswordFree = (delegate* unmanaged<byte*, void>)NativeLibrary.GetExport(secret, "secret_password_free"),
                    HashTableNew = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(glib, "g_hash_table_new"),
                    HashTableInsert = (delegate* unmanaged<nint, nint, nint, int>)NativeLibrary.GetExport(glib, "g_hash_table_insert"),
                    HashTableUnref = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(glib, "g_hash_table_unref"),
                    ErrorFree = (delegate* unmanaged<GError*, void>)NativeLibrary.GetExport(glib, "g_error_free"),
                    StrHash = NativeLibrary.GetExport(glib, "g_str_hash"),
                    StrEqual = NativeLibrary.GetExport(glib, "g_str_equal"),
                };
                unavailable = null;
                return api;
            }
            catch (EntryPointNotFoundException ex)
            {
                unavailable = $"The keyring library is too old ({ex.Message})";
                return null;
            }
        }
    }
}
