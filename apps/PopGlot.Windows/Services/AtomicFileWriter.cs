using System.IO;
using System.Text;

namespace PopGlot.Windows.Services;

/// <summary>
/// Shared atomic file writer for settings, history, vocabulary, and API config.
/// Writes to a process- and operation-unique temporary file, flushes to disk,
/// swaps atomically with brief retry on transient Windows sharing locks, and
/// cleans up temporary files on failure.
/// </summary>
internal static class AtomicFileWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int MaxMoveAttempts = 3;

    public static void WriteText(string path, string content, Encoding? encoding = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        var payload = (encoding ?? Utf8NoBom).GetBytes(content);
        WriteBytes(path, payload);
    }

    public static void WriteBytes(string path, byte[] payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(payload);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{path}.tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload, 0, payload.Length);
                stream.Flush(flushToDisk: true);
            }

            MoveWithRetry(tempPath, path);
        }
        finally
        {
            TryDeleteTemp(tempPath);
        }
    }

    private static void MoveWithRetry(string sourcePath, string destinationPath)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (
                attempt < MaxMoveAttempts &&
                ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    private static void TryDeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
