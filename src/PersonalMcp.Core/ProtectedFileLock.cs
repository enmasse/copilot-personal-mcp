using System.Collections.Concurrent;
using System.ComponentModel;

namespace PersonalMcp.Core;

public sealed class ProtectedFileLock : IDisposable, IAsyncDisposable
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessLocks = new(
        StringComparer.Ordinal);
    private readonly FileStream stream;
    private readonly SemaphoreSlim processLock;
    private bool disposed;

    private ProtectedFileLock(FileStream stream, SemaphoreSlim processLock)
    {
        this.stream = stream;
        this.processLock = processLock;
    }

    public static async Task<ProtectedFileLock> AcquireAsync(
        string path,
        CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SemaphoreSlim processLock = ProcessLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        await processLock.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var stream = new FileStream(
                        fullPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None);
                    return new ProtectedFileLock(stream, processLock);
                }
                catch (IOException exception) when (IsContention(exception))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
                }
            }
        }
        catch
        {
            processLock.Release();
            throw;
        }
    }

    public static ProtectedFileLock Acquire(string path)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SemaphoreSlim processLock = ProcessLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        processLock.Wait();
        try
        {
            while (true)
            {
                try
                {
                    var stream = new FileStream(
                        fullPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None);
                    return new ProtectedFileLock(stream, processLock);
                }
                catch (IOException exception) when (IsContention(exception))
                {
                    Thread.Sleep(TimeSpan.FromMilliseconds(100));
                }
            }
        }
        catch
        {
            processLock.Release();
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        stream.Dispose();
        processLock.Release();
    }

    public static bool IsContention(IOException exception)
    {
        if ((exception.HResult & 0xFFFF) is 32 or 33)
        {
            return true;
        }

        return exception.InnerException is Win32Exception native
            && native.NativeErrorCode is 11 or 13 or 35;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
