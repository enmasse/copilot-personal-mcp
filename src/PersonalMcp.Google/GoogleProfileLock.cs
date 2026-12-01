using System.Security.Cryptography;
using System.Text;
using PersonalMcp.Core;

namespace PersonalMcp.Google;

internal static class GoogleProfileLock
{
    internal static async Task<FileStream> AcquireAsync(
        string account,
        string? rootDirectory,
        CancellationToken cancellationToken)
    {
        AccountIdentity.RequireAccount(account);
        cancellationToken.ThrowIfCancellationRequested();
        string root = rootDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }

        string path = PathFor(account, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            }
        }
    }

    internal static string PathFor(string account, string root)
    {
        AccountIdentity.RequireAccount(account);
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account))).ToLowerInvariant();
        return Path.Combine(root, "PersonalMcp", "google", $"{name}.lock");
    }
}
