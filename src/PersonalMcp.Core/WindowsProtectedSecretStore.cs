using System.Security.Cryptography;
using System.Text;
using System.Runtime.Versioning;

namespace PersonalMcp.Core;

[SupportedOSPlatform("windows")]
public sealed class WindowsProtectedSecretStore : IProtectedSecretStore
{
    private readonly string root;

    public WindowsProtectedSecretStore(string? rootDirectory = null)
    {
        root = rootDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }
    }

    public bool Exists(string provider, string key) =>
        File.Exists(PathFor(provider, key, root));

    public byte[]? Read(string provider, string key)
    {
        string path = PathFor(provider, key, root);
        return File.Exists(path)
            ? ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)
            : null;
    }

    public void Write(string provider, string key, byte[] data)
    {
        string path = PathFor(provider, key, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    public void Delete(string provider, string key)
    {
        File.Delete(PathFor(provider, key, root));
    }

    private static string PathFor(string provider, string key, string root)
    {
        AccountIdentity.RequireProvider(provider);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(root, "PersonalMcp", provider, Convert.ToHexString(hash).ToLowerInvariant() + ".protected");
    }
}
