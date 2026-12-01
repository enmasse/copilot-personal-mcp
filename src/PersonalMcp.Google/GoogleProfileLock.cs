using PersonalMcp.Core;

namespace PersonalMcp.Google;

internal static class GoogleProfileLock
{
    internal static async Task<ProtectedFileLock> AcquireAsync(
        string account,
        string? rootDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = PathFor(account, rootDirectory);
        return await ProtectedFileLock.AcquireAsync(path, cancellationToken);
    }

    internal static string PathFor(string account, string? root = null) =>
        SecretStore.LockPath("google", account, root);
}
