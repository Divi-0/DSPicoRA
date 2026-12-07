using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Shared.Secrets;

/// <summary>
/// The macOS login Keychain: a generic password per login, service <c>DSPicoRA:&lt;host&gt;</c>, account = username. Uses
/// the older SecKeychain* calls (deprecated, but with plain C arguments and no CFDictionary to build). An unsigned build
/// (Mac users build from source) asks once after each rebuild whether DSPicoRA may read the item.
/// Not tried on a Mac yet.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class KeychainStore : ISecretStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ErrSecItemNotFound = -25300;
    private const int ErrSecUserCanceled = -128;

    private readonly ILogger<KeychainStore> _logger;

    public KeychainStore(ILogger<KeychainStore> logger)
    {
        _logger = logger;
    }

    public string? UnavailableReason => null;
    public string StoreName => "the macOS Keychain";

    public string? Read(SecretKey key)
    {
        byte[] service = Encoding.UTF8.GetBytes(key.KeychainService);
        byte[] account = Encoding.UTF8.GetBytes(key.Username);
        uint length;
        void* data;
        int status = Find(service, account, &length, &data, null);
        if (status != 0)
        {
            if (status is not ErrSecItemNotFound and not ErrSecUserCanceled)
                _logger.LogWarning("Keychain: reading the saved login failed (OSStatus {Status})", status);
            return null;
        }
        try
        {
            return length == 0 ? null : Encoding.UTF8.GetString((byte*)data, (int)length);
        }
        finally
        {
            SecKeychainItemFreeContent(null, data);
        }
    }

    public bool Write(SecretKey key, string secret)
    {
        byte[] service = Encoding.UTF8.GetBytes(key.KeychainService);
        byte[] account = Encoding.UTF8.GetBytes(key.Username);
        byte[] password = Encoding.UTF8.GetBytes(secret);
        try
        {
            nint item;
            int status = Find(service, account, null, null, &item);
            if (status == 0)
            {
                // the entry is there: change its password
                try
                {
                    fixed (byte* p = password)
                        status = SecKeychainItemModifyAttributesAndData(item, null, (uint)password.Length, p);
                }
                finally
                {
                    CFRelease(item);
                }
            }
            else if (status == ErrSecItemNotFound)
            {
                fixed (byte* s = service)
                fixed (byte* a = account)
                fixed (byte* p = password)
                    status = SecKeychainAddGenericPassword(0, (uint)service.Length, s, (uint)account.Length, a,
                        (uint)password.Length, p, null);
            }
            if (status != 0)
                _logger.LogWarning("Keychain: saving the login failed (OSStatus {Status})", status);
            return status == 0;
        }
        finally
        {
            Array.Clear(password);
        }
    }

    public bool Delete(SecretKey key)
    {
        byte[] service = Encoding.UTF8.GetBytes(key.KeychainService);
        byte[] account = Encoding.UTF8.GetBytes(key.Username);
        nint item;
        int status = Find(service, account, null, null, &item);
        if (status == 0)
        {
            try
            {
                status = SecKeychainItemDelete(item);
            }
            finally
            {
                CFRelease(item);
            }
        }
        if (status is 0 or ErrSecItemNotFound)
            return true;
        _logger.LogWarning("Keychain: removing the saved login failed (OSStatus {Status})", status);
        return false;
    }

    private static int Find(byte[] service, byte[] account, uint* length, void** data, nint* item)
    {
        fixed (byte* s = service)
        fixed (byte* a = account)
            return SecKeychainFindGenericPassword(0, (uint)service.Length, s, (uint)account.Length, a, length, data, item);
    }

    [LibraryImport(Security)]
    private static partial int SecKeychainFindGenericPassword(nint keychainOrArray, uint serviceNameLength, byte* serviceName,
        uint accountNameLength, byte* accountName, uint* passwordLength, void** passwordData, nint* itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainAddGenericPassword(nint keychain, uint serviceNameLength, byte* serviceName,
        uint accountNameLength, byte* accountName, uint passwordLength, void* passwordData, nint* itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(nint itemRef, void* attrList, uint length, void* data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(nint itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(void* attrList, void* data);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint cf);
}
