namespace PersonalMcp.Core;

public sealed record MigratedToken(string Account, byte[] Data);

public static class LegacyTokenMigration
{
    public static async Task<bool> MigrateAsync(
        string provider,
        string legacyName,
        Func<byte[], CancellationToken, Task<MigratedToken>> migrate,
        string? rootDirectory = null,
        IProtectedSecretStore? protectedStore = null,
        Func<string, string, string?, byte[]?>? readLegacy = null,
        CancellationToken cancellationToken = default)
    {
        AccountIdentity.RequireProvider(provider);
        var marker = new SecretStore(provider, $"legacy-migrated:{legacyName}", rootDirectory, protectedStore);
        if (marker.Read() is not null)
        {
            return false;
        }

        byte[]? legacy = (readLegacy ?? LegacySecretStore.Read)(provider, legacyName, rootDirectory);
        if (legacy is null)
        {
            return false;
        }

        MigratedToken token = await migrate(legacy, cancellationToken);
        using (ProtectedFileLock accountLock = ProtectedFileLock.Acquire(
            SecretStore.LockPath(provider, token.Account, rootDirectory)))
        {
            var destination = new SecretStore(provider, token.Account, rootDirectory, protectedStore);
            if (!destination.Exists)
            {
                destination.Write(token.Data);
            }

            new AccountStore(provider, rootDirectory, protectedStore).Add(token.Account);
            marker.Write([1]);
            return true;
        }
    }
}
