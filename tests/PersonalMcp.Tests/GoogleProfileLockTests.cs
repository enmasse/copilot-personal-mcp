using System.Diagnostics;
using System.Text;
using PersonalMcp.Core;
using PersonalMcp.Google;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class GoogleProfileLockTests
{
    [TestMethod]
    public async Task AlreadyCanceledRequestDoesNotCreateLockDirectory()
    {
        string root = Path.Combine(Environment.CurrentDirectory, $"google-lock-test-{Guid.NewGuid():N}");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => GoogleProfileLock.AcquireAsync("private", root, cancellation.Token));

        Assert.IsFalse(Directory.Exists(root));
    }

    [TestMethod]
    public async Task ProfileWaitsAcrossProcessesUntilThePreviousWriteCompletes()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Token protection requires Windows.");
        }

        string root = Path.Combine(Environment.CurrentDirectory, $"google-lock-test-{Guid.NewGuid():N}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Process? child = null;
        try
        {
            string directory = Path.Combine(root, "PersonalMcp", "google");
            Directory.CreateDirectory(directory);
            string marker = Path.Combine(root, "marker");
            File.WriteAllText(marker, "old");
            child = await StartLockHolderAsync(GoogleProfileLock.PathFor("one@example.com", root), marker, timeout.Token);

            Task<ProtectedFileLock> waiting = GoogleProfileLock.AcquireAsync("one@example.com", root, timeout.Token);
            Assert.IsFalse(waiting.IsCompleted);

            await ReleaseAsync(child, timeout.Token);
            using ProtectedFileLock acquired = await waiting;
            Assert.AreEqual("new", File.ReadAllText(marker));
        }
        finally
        {
            await CleanupAsync(child, root);
        }
    }

    [TestMethod]
    public async Task WaitingCanBeCanceledWithoutBlockingOtherProfile()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Token protection requires Windows.");
        }

        string root = Path.Combine(Environment.CurrentDirectory, $"google-lock-test-{Guid.NewGuid():N}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var cancellation = new CancellationTokenSource();
        Process? child = null;
        try
        {
            string directory = Path.Combine(root, "PersonalMcp", "google");
            Directory.CreateDirectory(directory);
            child = await StartLockHolderAsync(GoogleProfileLock.PathFor("one@example.com", root), null, timeout.Token);

            Task<ProtectedFileLock> waiting = GoogleProfileLock.AcquireAsync("one@example.com", root, cancellation.Token);
            Assert.IsFalse(waiting.IsCompleted);
            using ProtectedFileLock workLock = await GoogleProfileLock.AcquireAsync("two@example.com", root, timeout.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);

            await ReleaseAsync(child, timeout.Token);
            using ProtectedFileLock privateLock = await GoogleProfileLock.AcquireAsync("one@example.com", root, timeout.Token);
        }
        finally
        {
            await CleanupAsync(child, root);
        }
    }

    private static async Task<Process> StartLockHolderAsync(string path, string? marker, CancellationToken cancellationToken)
    {
        string quotedPath = path.Replace("'", "''");
        string writeMarker = marker is null ? "" : $"[System.IO.File]::WriteAllText('{marker.Replace("'", "''")}', 'new');";
        string script = $"""
            $ErrorActionPreference = 'Stop'
            $lock = [System.IO.File]::Open('{quotedPath}', [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
            [Console]::WriteLine('ready')
            [Console]::In.ReadLine() | Out-Null
            {writeMarker}
            $lock.Dispose()
            """;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encoded);
        Process child = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start lock holder.");
        try
        {
            Assert.AreEqual("ready", await child.StandardOutput.ReadLineAsync(cancellationToken));
            return child;
        }
        catch
        {
            child.StandardInput.Close();
            await child.WaitForExitAsync(cancellationToken);
            child.Dispose();
            throw;
        }
    }

    private static async Task ReleaseAsync(Process child, CancellationToken cancellationToken)
    {
        await child.StandardInput.WriteLineAsync("release");
        child.StandardInput.Close();
        await child.WaitForExitAsync(cancellationToken);
        Assert.AreEqual(0, child.ExitCode, await child.StandardError.ReadToEndAsync(cancellationToken));
    }

    private static async Task CleanupAsync(Process? child, string root)
    {
        if (child is not null)
        {
            if (!child.HasExited)
            {
                child.StandardInput.Close();
                await child.WaitForExitAsync();
            }

            child.Dispose();
        }

        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
