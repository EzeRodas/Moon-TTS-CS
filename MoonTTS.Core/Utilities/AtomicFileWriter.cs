namespace MoonTTS.Core.Utilities;

/* File Structure:
        - AtomicFileWriter (Class)
            - WriteAtomic(string targetPath, Action<Stream> writeAction) : void
            - WriteAtomicAsync(string targetPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken) : Task
            - BuildTempPath(string targetPath) : string
            - TryDelete(string path) : void
*/

/* Writes files atomically via a process- and operation-unique temp file, flush-to-disk, and overwrite rename */
public static class AtomicFileWriter
{
    /* Synchronously writes content to a unique sibling temp file, flushes to disk, and moves it into place */
    public static void WriteAtomic(string targetPath, Action<Stream> writeAction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(writeAction);

        string? directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = BuildTempPath(targetPath);
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                writeAction(fs);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /* Asynchronously writes raw bytes to a unique sibling temp file, flushes to disk, and moves it into place */
    public static async Task WriteAtomicAsync(
        string targetPath,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        string? directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = BuildTempPath(targetPath);
        try
        {
            await using (var fs = new FileStream(
                             tempPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 65536,
                             FileOptions.Asynchronous))
            {
                await fs.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /* Builds a unique sibling temporary file path scoped to the current process and operation */
    private static string BuildTempPath(string targetPath) =>
        $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";

    /* Best-effort removal of a leftover temp file after a failed write */
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            /* Ignore cleanup failures so the original write exception propagates */
        }
    }
}
