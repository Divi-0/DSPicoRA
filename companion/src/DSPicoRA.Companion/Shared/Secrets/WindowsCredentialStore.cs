using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Shared.Secrets;

/// <summary>
/// Windows Credential Manager (advapi32 Cred*): a generic credential per login, target <c>DSPicoRA:&lt;host&gt;:&lt;username&gt;</c>,
/// kept on this PC (it doesn't roam with a domain profile) and encrypted per user by Windows. Users see it under
/// Control Panel → Credential Manager → Windows Credentials.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsCredentialStore : ISecretStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    private readonly ILogger<WindowsCredentialStore> _logger;

    public WindowsCredentialStore(ILogger<WindowsCredentialStore> logger)
    {
        _logger = logger;
    }

    public string? UnavailableReason => null;
    public string StoreName => "Windows Credential Manager";

    public string? Read(SecretKey key)
    {
        Credential* cred;
        if (!CredRead(key.CredentialTarget, CredTypeGeneric, 0, &cred))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != ErrorNotFound)
                _logger.LogWarning("Credential Manager: reading the saved login failed (error {Error})", error);
            return null;
        }
        try
        {
            if (cred->CredentialBlob == null || cred->CredentialBlobSize == 0)
                return null;
            return Encoding.UTF8.GetString(cred->CredentialBlob, (int)cred->CredentialBlobSize);
        }
        finally
        {
            CredFree(cred);
        }
    }

    public bool Write(SecretKey key, string secret)
    {
        byte[] blob = Encoding.UTF8.GetBytes(secret);
        fixed (char* target = key.CredentialTarget)
        fixed (char* user = key.Username)
        fixed (byte* data = blob)
        {
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                UserName = user,
                CredentialBlob = data,
                CredentialBlobSize = (uint)blob.Length,
                Persist = CredPersistLocalMachine,
            };
            bool ok = CredWrite(&cred, 0);
            Array.Clear(blob);
            if (!ok)
                _logger.LogWarning("Credential Manager: saving the login failed (error {Error})", Marshal.GetLastPInvokeError());
            return ok;
        }
    }

    public bool Delete(SecretKey key)
    {
        if (CredDelete(key.CredentialTarget, CredTypeGeneric, 0))
            return true;
        int error = Marshal.GetLastPInvokeError();
        if (error == ErrorNotFound)
            return true;
        _logger.LogWarning("Credential Manager: removing the saved login failed (error {Error})", error);
        return false;
    }

    /// <summary>CREDENTIALW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public uint LastWrittenLow, LastWrittenHigh; // FILETIME: two DWORDs, 4-byte aligned
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public void* Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, Credential** credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    private static partial void CredFree(void* buffer);
}
