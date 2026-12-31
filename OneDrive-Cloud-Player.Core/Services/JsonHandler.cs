using System.Diagnostics;

namespace OneDrive_Cloud_Player.Core.Services;

public class JsonHandler
{
    private readonly string _baseDirectory;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonHandler(string? baseDirectory = null)
    {
        _baseDirectory = baseDirectory ?? AppStoragePaths.GetAppDataDirectory();
        Directory.CreateDirectory(_baseDirectory);
    }

    public async Task<string?> ReadJsonAsync(string fileName, CancellationToken cancellationToken = default)
    {
        string fullPath = Path.Combine(_baseDirectory, fileName);
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            await using FileStream lockStream = await AcquireCrossProcessLockAsync(fullPath, cancellationToken).ConfigureAwait(false);
            return await ReadFileInternalAsync(fullPath, fileName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task WriteJsonAsync(string jsonToWrite, string fileName, CancellationToken cancellationToken = default)
    {
        string fullPath = Path.Combine(_baseDirectory, fileName);
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            await using FileStream lockStream = await AcquireCrossProcessLockAsync(fullPath, cancellationToken).ConfigureAwait(false);
            await WriteFileAtomicallyInternalAsync(fullPath, fileName, jsonToWrite, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>
    /// Atomically reads, transforms, and replaces a JSON file under an in-process and cross-process lock.
    /// Returning <see langword="null"/> from <paramref name="transform"/> skips writing.
    /// </summary>
    public async Task ReadModifyWriteJsonAsync(
        string fileName,
        Func<string?, string?> transform,
        CancellationToken cancellationToken = default)
    {
        string fullPath = Path.Combine(_baseDirectory, fileName);
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            await using FileStream lockStream = await AcquireCrossProcessLockAsync(fullPath, cancellationToken).ConfigureAwait(false);
            string? existing = await ReadFileInternalAsync(fullPath, fileName, cancellationToken).ConfigureAwait(false);
            string? updated = transform(existing);
            if (updated is null)
            {
                return;
            }

            await WriteFileAtomicallyInternalAsync(fullPath, fileName, updated, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task DeleteFileAsync(string fileName, CancellationToken cancellationToken = default)
    {
        string fullPath = Path.Combine(_baseDirectory, fileName);
        string lockPath = fullPath + ".lock";
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(_baseDirectory))
            {
                return;
            }

            await using (await AcquireCrossProcessLockAsync(fullPath, cancellationToken).ConfigureAwait(false))
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }

            TryDeleteFile(lockPath);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private static async Task<string?> ReadFileInternalAsync(
        string fullPath,
        string fileName,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(fullPath))
            {
                return null;
            }

            string content = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
            Debug.WriteLine($" + Retrieved JSON from {fileName}.");
            return content;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static async Task WriteFileAtomicallyInternalAsync(
        string fullPath,
        string fileName,
        string jsonToWrite,
        CancellationToken cancellationToken)
    {
        string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, jsonToWrite, cancellationToken).ConfigureAwait(false);
            const int maxReplaceAttempts = 5;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < maxReplaceAttempts && (ex is IOException or UnauthorizedAccessException))
                {
                    await Task.Delay(10 * attempt, cancellationToken).ConfigureAwait(false);
                }
            }

            Debug.WriteLine($" + Written JSON to {fileName}.");
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static async Task<FileStream> AcquireCrossProcessLockAsync(string fullPath, CancellationToken cancellationToken)
    {
        string lockPath = fullPath + ".lock";
        const int maxAttempts = 50;
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (Exception ex) when (attempt < maxAttempts && (ex is IOException or UnauthorizedAccessException))
            {
                await Task.Delay(Math.Min(50, 5 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of orphaned temp files.
        }
    }
}
