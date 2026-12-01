using System.Text.Json;

namespace PersonalMcp.Core;

public interface IProtectedSecretStore
{
    bool Exists(string provider, string key);

    byte[]? Read(string provider, string key);

    void Write(string provider, string key, byte[] data);

    void Delete(string provider, string key);
}

public sealed class SecretStore
{
    private const string TokenPrefix = "token:";
    private readonly IProtectedSecretStore store;
    private readonly string provider;
    private readonly string key;

    public SecretStore(
        string provider,
        string account,
        string? rootDirectory = null,
        IProtectedSecretStore? store = null)
    {
        this.provider = AccountIdentity.RequireProvider(provider);
        AccountIdentity.RequireAccount(account);
        if (rootDirectory is not null && !Path.IsPathFullyQualified(rootDirectory))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }

        key = $"{TokenPrefix}{account}";
        this.store = store ?? ProtectedSecretStore.Create(rootDirectory);
    }

    public bool Exists =>
        store.Exists(provider, key);

    public byte[]? Read() =>
        store.Read(provider, key);

    public void Write(byte[] data) =>
        store.Write(provider, key, data);

    public void Delete() =>
        store.Delete(provider, key);

    public static string LockPath(string provider, string account, string? rootDirectory = null)
    {
        provider = AccountIdentity.RequireProvider(provider);
        account = AccountIdentity.RequireAccount(account);
        string root = rootDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }

        byte[] hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(account));
        return Path.Combine(
            root,
            "PersonalMcp",
            provider,
            $"{Convert.ToHexString(hash).ToLowerInvariant()}.lock");
    }
}

public sealed class AccountStore
{
    private const string CatalogKey = "accounts";
    private readonly IProtectedSecretStore store;
    private readonly string provider;
    private readonly string lockPath;

    public AccountStore(string provider, string? rootDirectory = null, IProtectedSecretStore? store = null)
    {
        this.provider = AccountIdentity.RequireProvider(provider);
        if (rootDirectory is not null && !Path.IsPathFullyQualified(rootDirectory))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }

        string root = rootDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        this.store = store ?? ProtectedSecretStore.Create(rootDirectory);
        lockPath = Path.Combine(root, "PersonalMcp", provider, "accounts.lock");
    }

    public IReadOnlyList<string> List()
    {
        byte[]? data = store.Read(provider, CatalogKey);
        if (data is null)
        {
            return [];
        }

        return JsonSerializer.Deserialize<string[]>(data)?
            .Select(AccountIdentity.RequireAccount)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray()
            ?? throw new InvalidDataException("The protected account catalog is invalid.");
    }

    public void Add(string account)
    {
        account = AccountIdentity.RequireAccount(account);
        using ProtectedFileLock catalogLock = ProtectedFileLock.Acquire(lockPath);
        string[] accounts = List().Append(account)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        store.Write(provider, CatalogKey, JsonSerializer.SerializeToUtf8Bytes(accounts));
    }
}

public static class AccountIdentity
{
    public static string RequireProvider(string provider)
    {
        if (provider is not ("google" or "microsoft"))
        {
            throw new ArgumentException("Provider must be google or microsoft.", nameof(provider));
        }

        return provider;
    }

    public static string RequireAccount(string account)
    {
        if (string.IsNullOrWhiteSpace(account)
            || account.Length > 320
            || account.Any(char.IsControl))
        {
            throw new ArgumentException("Account must be a provider identity.", nameof(account));
        }

        return account.Trim();
    }
}

public static class LegacySecretStore
{
    public static byte[]? Read(string provider, string legacyName, string? rootDirectory = null)
    {
        AccountIdentity.RequireProvider(provider);
        if (!((provider == "google" && legacyName is "private" or "work")
            || (provider == "microsoft" && legacyName == "outlook")))
        {
            throw new ArgumentException("Unknown legacy account name.", nameof(legacyName));
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        string root = rootDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }

        string path = Path.Combine(root, "PersonalMcp", provider, $"{legacyName}.token");
        return File.Exists(path)
            ? System.Security.Cryptography.ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)
            : null;
    }
}

public static class ProtectedSecretStore
{
    public static IProtectedSecretStore Create(string? rootDirectory = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return CreateFor(SecretStorePlatform.Windows, rootDirectory);
        }

        if (OperatingSystem.IsMacOS())
        {
            return CreateFor(SecretStorePlatform.MacOS, rootDirectory);
        }

        if (OperatingSystem.IsLinux())
        {
            return CreateFor(SecretStorePlatform.Linux, rootDirectory);
        }

        throw new PlatformNotSupportedException("Protected secret storage is unavailable on this platform.");
    }

    public static IProtectedSecretStore CreateFor(SecretStorePlatform platform, string? rootDirectory = null) =>
        platform switch
        {
            SecretStorePlatform.Windows when OperatingSystem.IsWindows() => new WindowsProtectedSecretStore(rootDirectory),
            SecretStorePlatform.MacOS when OperatingSystem.IsMacOS() => new MacosKeychainSecretStore(),
            SecretStorePlatform.Linux when OperatingSystem.IsLinux() => new LinuxSecretServiceStore(),
            _ => throw new PlatformNotSupportedException("Protected secret storage is unavailable on this platform."),
        };

    public static Type ImplementationTypeFor(SecretStorePlatform platform) =>
        platform switch
        {
            SecretStorePlatform.Windows => typeof(WindowsProtectedSecretStore),
            SecretStorePlatform.MacOS => typeof(MacosKeychainSecretStore),
            SecretStorePlatform.Linux => typeof(LinuxSecretServiceStore),
            _ => throw new PlatformNotSupportedException("Protected secret storage is unavailable on this platform."),
        };
}

public enum SecretStorePlatform
{
    Windows,
    MacOS,
    Linux,
}
