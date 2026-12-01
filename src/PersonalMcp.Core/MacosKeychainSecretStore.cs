using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace PersonalMcp.Core;

[SupportedOSPlatform("osx")]
public sealed class MacosKeychainSecretStore : IProtectedSecretStore
{
    private const int ItemNotFound = -25300;

    public bool Exists(string provider, string key)
    {
        IntPtr data = IntPtr.Zero;
        IntPtr item = IntPtr.Zero;
        try
        {
            int status = Find(provider, key, out _, out data, out item);
            if (status == ItemNotFound)
            {
                return false;
            }

            ThrowOnError(status);
            return true;
        }
        finally
        {
            Free(data, item);
        }
    }

    public byte[]? Read(string provider, string key)
    {
        IntPtr data = IntPtr.Zero;
        IntPtr item = IntPtr.Zero;
        try
        {
            int status = Find(provider, key, out uint length, out data, out item);
            if (status == ItemNotFound)
            {
                return null;
            }

            ThrowOnError(status);
            byte[] result = new byte[checked((int)length)];
            Marshal.Copy(data, result, 0, result.Length);
            return result;
        }
        finally
        {
            Free(data, item);
        }
    }

    public void Write(string provider, string key, byte[] data)
    {
        byte[] service = Encoding.UTF8.GetBytes(Service(provider));
        byte[] account = Encoding.UTF8.GetBytes(key);
        IntPtr foundData = IntPtr.Zero;
        IntPtr item = IntPtr.Zero;
        try
        {
            int findStatus = Find(provider, key, out _, out foundData, out item);
            if (findStatus == 0)
            {
                ThrowOnError(SecKeychainItemModifyAttributesAndData(
                    item,
                    IntPtr.Zero,
                    (uint)data.Length,
                    data));
                return;
            }

            if (findStatus != ItemNotFound)
            {
                ThrowOnError(findStatus);
            }
        }
        finally
        {
            Free(foundData, item);
        }

        int status = SecKeychainAddGenericPassword(
            IntPtr.Zero,
            (uint)service.Length,
            service,
            (uint)account.Length,
            account,
            (uint)data.Length,
            data,
            out IntPtr addedItem);
        if (addedItem != IntPtr.Zero)
        {
            CFRelease(addedItem);
        }

        ThrowOnError(status);
    }

    public void Delete(string provider, string key)
    {
        IntPtr data = IntPtr.Zero;
        IntPtr item = IntPtr.Zero;
        try
        {
            int status = Find(provider, key, out _, out data, out item);
            if (status == ItemNotFound)
            {
                return;
            }

            ThrowOnError(status);
            ThrowOnError(SecKeychainItemDelete(item));
            item = IntPtr.Zero;
        }
        finally
        {
            Free(data, item);
        }
    }

    private static int Find(
        string provider,
        string key,
        out uint length,
        out IntPtr data,
        out IntPtr item)
    {
        byte[] service = Encoding.UTF8.GetBytes(Service(provider));
        byte[] account = Encoding.UTF8.GetBytes(key);
        return SecKeychainFindGenericPassword(
            IntPtr.Zero,
            (uint)service.Length,
            service,
            (uint)account.Length,
            account,
            out length,
            out data,
            out item);
    }

    private static string Service(string provider) =>
        $"PersonalMcp:{AccountIdentity.RequireProvider(provider)}";

    private static void Free(IntPtr data, IntPtr item)
    {
        if (data != IntPtr.Zero)
        {
            SecKeychainItemFreeContent(IntPtr.Zero, data);
        }

        if (item != IntPtr.Zero)
        {
            CFRelease(item);
        }
    }

    private static void ThrowOnError(int status)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"macOS Keychain operation failed with OSStatus {status}.");
        }
    }

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainAddGenericPassword(
        IntPtr keychain,
        uint serviceNameLength,
        byte[] serviceName,
        uint accountNameLength,
        byte[] accountName,
        uint passwordLength,
        byte[] passwordData,
        out IntPtr itemRef);

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainFindGenericPassword(
        IntPtr keychainOrArray,
        uint serviceNameLength,
        byte[] serviceName,
        uint accountNameLength,
        byte[] accountName,
        out uint passwordLength,
        out IntPtr passwordData,
        out IntPtr itemRef);

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainItemFreeContent(IntPtr attributeList, IntPtr data);

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainItemDelete(IntPtr itemRef);

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainItemModifyAttributesAndData(
        IntPtr itemRef,
        IntPtr attributes,
        uint dataLength,
        byte[] data);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr reference);
}
