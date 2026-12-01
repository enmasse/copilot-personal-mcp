using System.Text;
using System.ComponentModel;
using System.Runtime.Versioning;
using PersonalMcp.Core;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class SecretStoreTests
{
    [TestMethod]
    public void RejectsInvalidProvidersAccountsAndRelativeStoragePaths()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new SecretStore("other", "account@example.com"));
        Assert.ThrowsExactly<ArgumentException>(() => new SecretStore("google", ""));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            new SecretStore("google", "account@example.com", "relative"));
    }

    [TestMethod]
    public void AccountsAreIsolatedAndCatalogContainsNoTokenMaterial()
    {
        var backend = new MemoryProtectedStore();
        var first = new SecretStore("google", "one@example.com", store: backend);
        var second = new SecretStore("google", "two@example.com", store: backend);
        first.Write(Encoding.UTF8.GetBytes("first-token"));
        second.Write(Encoding.UTF8.GetBytes("second-token"));
        var accounts = new AccountStore("google", store: backend);
        accounts.Add("two@example.com");
        accounts.Add("one@example.com");

        Assert.AreEqual("first-token", Encoding.UTF8.GetString(first.Read()!));
        Assert.AreEqual("second-token", Encoding.UTF8.GetString(second.Read()!));
        CollectionAssert.AreEqual(new[] { "one@example.com", "two@example.com" }, accounts.List().ToArray());
        Assert.IsFalse(Encoding.UTF8.GetString(backend.SerializedValue("google", "accounts"))
            .Contains("token", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void PlatformFactorySelectsAProtectedImplementation()
    {
        IProtectedSecretStore store = ProtectedSecretStore.Create(Path.GetTempPath());
        if (OperatingSystem.IsWindows())
        {
            Assert.IsInstanceOfType<WindowsProtectedSecretStore>(store);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.IsInstanceOfType<MacosKeychainSecretStore>(store);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.IsInstanceOfType<LinuxSecretServiceStore>(store);
        }
        else
        {
            Assert.Inconclusive("The platform is not supported.");
        }
    }

    [TestMethod]
    public void EverySupportedPlatformMapsToAProtectedImplementation()
    {
        Assert.AreEqual(typeof(WindowsProtectedSecretStore),
            ProtectedSecretStore.ImplementationTypeFor(SecretStorePlatform.Windows));
        Assert.AreEqual(typeof(MacosKeychainSecretStore),
            ProtectedSecretStore.ImplementationTypeFor(SecretStorePlatform.MacOS));
        Assert.AreEqual(typeof(LinuxSecretServiceStore),
            ProtectedSecretStore.ImplementationTypeFor(SecretStorePlatform.Linux));
    }

    [TestMethod]
    public void WindowsFilesAreDpapiProtectedAndAccountKeysAreNotPaths()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("DPAPI protection requires Windows.");
        }

        string directory = Path.Combine(Path.GetTempPath(), $"personal-mcp-test-{Guid.NewGuid():N}");
        try
        {
            var store = new SecretStore("google", "../one@example.com", directory);
            store.Write(Encoding.UTF8.GetBytes("test-token"));
            string file = Directory.GetFiles(Path.Combine(directory, "PersonalMcp", "google"), "*.protected").Single();

            Assert.IsFalse(Path.GetFileName(file).Contains("one@example.com", StringComparison.Ordinal));
            Assert.IsFalse(File.ReadAllBytes(file).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes("test-token")));
            Assert.AreEqual("test-token", Encoding.UTF8.GetString(store.Read()!));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task LegacyTokenMigrationCopiesThenMarksAndPreservesSource()
    {
            var backend = new MemoryProtectedStore();
            byte[] legacy = Encoding.UTF8.GetBytes("legacy-protected-token");
            int reads = 0;
            int migrations = 0;

            bool migrated = await LegacyTokenMigration.MigrateAsync(
                "google",
                "private",
                (data, _) =>
                {
                    migrations++;
                    Assert.AreSame(legacy, data);
                    return Task.FromResult(new MigratedToken("account@example.com", Encoding.UTF8.GetBytes("new-token")));
                },
                protectedStore: backend,
                readLegacy: (_, _, _) =>
                {
                    reads++;
                    return legacy;
                });
            bool repeated = await LegacyTokenMigration.MigrateAsync(
                "google",
                "private",
                (_, _) => throw new AssertFailedException("Migration must not run again."),
                protectedStore: backend,
                readLegacy: (_, _, _) =>
                {
                    reads++;
                    return legacy;
                });

            Assert.IsTrue(migrated);
            Assert.IsFalse(repeated);
            Assert.AreEqual(1, reads);
            Assert.AreEqual(1, migrations);
            Assert.AreEqual("new-token", Encoding.UTF8.GetString(
                new SecretStore("google", "account@example.com", store: backend).Read()!));
            CollectionAssert.AreEqual(
                new[] { "account@example.com" },
                new AccountStore("google", store: backend).List().ToArray());
            Assert.AreEqual("legacy-protected-token", Encoding.UTF8.GetString(legacy));
    }

    [TestMethod]
    public async Task FailedLegacyTokenMigrationIsRetryableAndDoesNotMarkSuccess()
    {
            var backend = new MemoryProtectedStore();
            int attempts = 0;

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                LegacyTokenMigration.MigrateAsync(
                    "microsoft",
                    "outlook",
                    (_, _) => throw new InvalidDataException("Identity lookup failed."),
                    protectedStore: backend,
                    readLegacy: (_, _, _) => [1, 2, 3]));
            bool migrated = await LegacyTokenMigration.MigrateAsync(
                "microsoft",
                "outlook",
                (_, _) =>
                {
                    attempts++;
                    return Task.FromResult(new MigratedToken("account@example.com", [4, 5, 6]));
                },
                protectedStore: backend,
                readLegacy: (_, _, _) => [1, 2, 3]);

            Assert.IsTrue(migrated);
            Assert.AreEqual(1, attempts);
            Assert.IsNotNull(new SecretStore("microsoft", "legacy-migrated:outlook", store: backend).Read());
    }

    [TestMethod]
    public async Task LegacyMigrationDoesNotReplaceAnAlreadyAuthorizedAccount()
    {
        var backend = new MemoryProtectedStore();
        var destination = new SecretStore("google", "account@example.com", store: backend);
        destination.Write(Encoding.UTF8.GetBytes("newer-token"));

        await LegacyTokenMigration.MigrateAsync(
            "google",
            "private",
            (_, _) => Task.FromResult(new MigratedToken(
                "account@example.com",
                Encoding.UTF8.GetBytes("legacy-token"))),
            protectedStore: backend,
            readLegacy: (_, _, _) => Encoding.UTF8.GetBytes("legacy-source"));

        Assert.AreEqual("newer-token", Encoding.UTF8.GetString(destination.Read()!));
        CollectionAssert.AreEqual(
            new[] { "account@example.com" },
            new AccountStore("google", store: backend).List().ToArray());
    }

    [TestMethod]
    public async Task ConcurrentAccountUpdatesDoNotLoseCatalogEntries()
    {
        var backend = new MemoryProtectedStore();
        string root = Path.Combine(Path.GetTempPath(), $"personal-mcp-accounts-{Guid.NewGuid():N}");
        try
        {
            string[] accounts = Enumerable.Range(0, 40)
                .Select(index => $"account-{index}@example.com")
                .ToArray();
            Task[] writes = accounts.Select(account => Task.Run(() =>
                new AccountStore("google", root, backend).Add(account))).ToArray();

            await Task.WhenAll(writes);

            CollectionAssert.AreEqual(
                accounts.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                new AccountStore("google", root, backend).List().ToArray());
            Assert.IsTrue(File.Exists(
                Path.Combine(root, "PersonalMcp", "google", "accounts.lock")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public void UnixLockContentionIsDistinguishedFromUnrelatedIoFailures()
    {
        Assert.IsTrue(ProtectedFileLock.IsContention(new IOException(
            "temporarily unavailable", new Win32Exception(11))));
        Assert.IsTrue(ProtectedFileLock.IsContention(new IOException(
            "busy", new Win32Exception(13))));
        Assert.IsFalse(ProtectedFileLock.IsContention(new IOException(
            "unrelated", new Win32Exception(5))));
    }

    [TestMethod]
    public async Task LegacyMigrationWaitsForTheAccountTokenLock()
    {
        var backend = new MemoryProtectedStore();
        string root = Path.Combine(Path.GetTempPath(), $"personal-mcp-migration-lock-{Guid.NewGuid():N}");
        var transformed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using ProtectedFileLock held = ProtectedFileLock.Acquire(
            SecretStore.LockPath("google", "account@example.com", root));
        try
        {
            Task<bool> migration = Task.Run(() => LegacyTokenMigration.MigrateAsync(
                "google",
                "private",
                (_, _) =>
                {
                    transformed.SetResult();
                    return Task.FromResult(new MigratedToken(
                        "account@example.com",
                        Encoding.UTF8.GetBytes("migrated-token")));
                },
                root,
                backend,
                readLegacy: (_, _, _) => Encoding.UTF8.GetBytes("legacy-token")));

            await transformed.Task;

            Assert.IsFalse(migration.IsCompleted);
            held.Dispose();
            Assert.IsTrue(await migration);
            Assert.AreEqual("migrated-token", Encoding.UTF8.GetString(
                new SecretStore("google", "account@example.com", root, backend).Read()!));
        }
        finally
        {
            held.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public void WindowsLegacyReaderUnprotectsWithoutDeletingTheSource()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Legacy files were protected with Windows DPAPI.");
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), $"personal-mcp-legacy-{Guid.NewGuid():N}");
        string directory = Path.Combine(root, "PersonalMcp", "google");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "private.token");
        ProtectLegacy(path);
        try
        {
            byte[]? result = LegacySecretStore.Read("google", "private", root);

            Assert.AreEqual("legacy-token", Encoding.UTF8.GetString(result!));
            Assert.IsTrue(File.Exists(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ProtectLegacy(string path) =>
        File.WriteAllBytes(path, System.Security.Cryptography.ProtectedData.Protect(
            Encoding.UTF8.GetBytes("legacy-token"),
            null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser));

    internal sealed class MemoryProtectedStore : IProtectedSecretStore
    {
        private readonly Dictionary<(string Provider, string Key), byte[]> values = [];

        public bool Exists(string provider, string key) =>
            values.ContainsKey((provider, key));

        public byte[]? Read(string provider, string key) =>
            values.TryGetValue((provider, key), out byte[]? data) ? data.ToArray() : null;

        public void Write(string provider, string key, byte[] data) =>
            values[(provider, key)] = data.ToArray();

        public void Delete(string provider, string key) =>
            values.Remove((provider, key));

        public byte[] SerializedValue(string provider, string key) =>
            values[(provider, key)];
    }
}
