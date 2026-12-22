using System.Security.Cryptography;
using System.Text;

namespace DarkDownloader.Core.Downloads;

/// <summary>Result of a completed, size-limited download write.</summary>
public sealed record StoredDownload(string FileName, string FullPath, long BytesWritten, string Sha256);

/// <summary>
/// Writes an untrusted response stream into a user-selected directory.
/// A temporary file is created in that directory and moved into place only
/// after the stream has completed and its SHA-256 has been calculated.
/// Existing files are never overwritten.
/// </summary>
public sealed class SafeDownloadWriter
{
    private const int BufferSize = 64 * 1024;
    private const int MaximumUnexplainedDenials = 32;
    private readonly string _rootDirectory;

    public SafeDownloadWriter(string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        _rootDirectory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(_rootDirectory);
    }

    public async Task<StoredDownload> WriteAsync(
        Stream source,
        string suggestedFileName,
        long maximumBytes,
        CancellationToken cancellationToken = default,
        IProgress<DownloadProgress>? progress = null,
        long? totalBytes = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("Source stream must be readable.", nameof(source));
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (totalBytes is < 0 || totalBytes > maximumBytes)
            throw new ArgumentOutOfRangeException(nameof(totalBytes));

        var safeName = SanitizeFileName(suggestedFileName);
        var temporaryPath = Path.Combine(_rootDirectory, $".darkdl-{Guid.NewGuid():N}.part");
        long total = 0;

        try
        {
            string digest;
            await using (var destination = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                SetPrivateFilePermissions(temporaryPath);
                var buffer = new byte[BufferSize];
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;

                    if (read > maximumBytes - total)
                        throw new InvalidDataException("Download exceeds the configured size limit.");

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    total += read;
                    progress?.Report(new DownloadProgress(total, totalBytes));
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }

            // A declared Content-Length is part of the response integrity contract.
            // Never publish a file when the body ended early or exceeded that length.
            if (totalBytes.HasValue && total != totalBytes.Value)
                throw new InvalidDataException(
                    $"Downloaded byte count ({total}) does not match Content-Length ({totalBytes.Value}).");

            var (finalName, finalPath) = PublishWithoutOverwrite(temporaryPath, safeName);
            return new StoredDownload(finalName, finalPath, total, digest);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    /// <summary>
    /// Publishes a completed partial file into the destination directory. The
    /// source is copied to a destination-local temporary file, size-checked and
    /// hashed before an atomic no-overwrite move.
    /// </summary>
    public async Task<StoredDownload> PublishPartialAsync(
        string partialPath,
        string suggestedFileName,
        long expectedBytes,
        long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partialPath);
        if (expectedBytes < 0 || expectedBytes > maximumBytes || maximumBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(expectedBytes));

        var sourceInfo = new FileInfo(Path.GetFullPath(partialPath));
        sourceInfo.Refresh();
        if (sourceInfo.LinkTarget is not null ||
            (sourceInfo.Exists && (sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new InvalidDataException("Partial download source must not be a symbolic link or reparse point.");

        var safeName = SanitizeFileName(suggestedFileName);
        var temporaryPath = Path.Combine(_rootDirectory, $".darkdl-{Guid.NewGuid():N}.part");
        long total = 0;
        try
        {
            string digest;
            await using (var source = new FileStream(sourceInfo.FullName, FileMode.Open, FileAccess.Read,
                FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var destination = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                SetPrivateFilePermissions(temporaryPath);
                var buffer = new byte[BufferSize];
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    if (read > maximumBytes - total)
                        throw new InvalidDataException("Partial download exceeds the configured size limit.");
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    total += read;
                }
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }

            if (total != expectedBytes)
                throw new InvalidDataException("Partial file length does not match its committed metadata.");
            var (finalName, finalPath) = PublishWithoutOverwrite(temporaryPath, safeName);
            return new StoredDownload(finalName, finalPath, total, digest);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    public static string SanitizeFileName(string suggestedFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedFileName);

        var builder = new StringBuilder(Math.Min(suggestedFileName.Length, 180));
        foreach (var character in suggestedFileName)
        {
            if (builder.Length >= 180) break;
            if (char.IsControl(character) || character is '/' or '\\' or ':' ||
                Path.GetInvalidFileNameChars().Contains(character))
                builder.Append('_');
            else
                builder.Append(character);
        }

        var result = builder.ToString().Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(result) || result is "." or "..")
            result = "download";

        var stem = Path.GetFileNameWithoutExtension(result);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        if (reserved.Contains(stem)) result = "_" + result;
        return result;
    }

    private (string Name, string Path) PublishWithoutOverwrite(string temporaryPath, string safeName)
    {
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var extension = Path.GetExtension(safeName);
        var prefix = _rootDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? _rootDirectory
            : _rootDirectory + Path.DirectorySeparatorChar;

        var unexplainedDenials = 0;
        for (var index = 0; index < 10_000; index++)
        {
            var candidate = index == 0 ? safeName : $"{stem} ({index}){extension}";
            var fullPath = Path.GetFullPath(Path.Combine(_rootDirectory, candidate));
            if (!fullPath.StartsWith(prefix, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("Resolved destination escaped the selected directory.");

            // A sidecar reservation serializes publishers for this exact name.
            // The final file itself is still created by an atomic no-overwrite
            // move, so no partially copied file can appear as a completed download.
            var reservationName = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(candidate))).ToLowerInvariant();
            var reservationPath = Path.Combine(_rootDirectory, $".darkdl-reserve-{reservationName}");
            FileStream reservation;
            try
            {
                reservation = new FileStream(reservationPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 1, FileOptions.None);
                SetPrivateFilePermissions(reservationPath);
            }
            catch (IOException)
            {
                // The candidate reservation may have been claimed concurrently.
                // Move to the next suffix rather than relying on a racy existence check.
                continue;
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() &&
                unexplainedDenials < MaximumUnexplainedDenials)
            {
                // Windows reports access denied for a reservation that another
                // writer holds or is deleting. It may vanish before we could
                // check for it, so do not rely on File.Exists. A real permission
                // problem persists and is rethrown after the bounded attempts.
                if (!File.Exists(reservationPath)) unexplainedDenials++;
                continue;
            }

            try
            {
                using (reservation)
                {
                    if (File.Exists(fullPath) || Directory.Exists(fullPath))
                        continue;

                    try
                    {
                        File.Move(temporaryPath, fullPath, overwrite: false);
                        return (candidate, fullPath);
                    }
                    catch (IOException) when (File.Exists(fullPath) || Directory.Exists(fullPath))
                    {
                        // A file outside this process may have claimed the name.
                    }
                    catch (UnauthorizedAccessException) when (File.Exists(fullPath) || Directory.Exists(fullPath))
                    {
                        // Windows may report an access error for a concurrent collision.
                    }
                }
            }
            finally
            {
                TryDelete(reservationPath);
            }
        }

        throw new IOException("Could not reserve a unique destination filename.");
    }

    private static void SetPrivateFilePermissions(string path)
    {
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
