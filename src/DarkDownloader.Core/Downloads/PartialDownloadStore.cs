using System.Text.Json;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Storage;

namespace DarkDownloader.Core.Downloads;

/// <summary>
/// Metadata for an interrupted transfer. Deliberately excludes the source URL,
/// query string, credentials, cookies and response headers other than the
/// selected representation validator.
/// </summary>
public sealed record PartialDownloadState(
    Guid RequestId,
    string Host,
    string FileName,
    long BytesReceived,
    long TotalBytes,
    ResumeValidator Validator,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Stores resumable bytes and minimal metadata in a private application-owned
/// directory. This is a persistence primitive only; callers must validate every
/// HTTP 206 response with PartialContentValidator before appending any bytes.
/// </summary>
public sealed class PartialDownloadStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly string _root;

    public PartialDownloadStore() : this(PrivateStateDirectory.ResolvePath()) { }

    public PartialDownloadStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _root = PrivateStateDirectory.EnsureCreated(directory);
    }

    public string GetPartialPath(Guid requestId) =>
        Path.Combine(_root, $".darkdl-{requestId:N}.part");

    public string GetMetadataPath(Guid requestId) =>
        Path.Combine(_root, $".darkdl-{requestId:N}.json");

    public async Task<PartialDownloadState> CreateAsync(
        Guid requestId,
        string host,
        string fileName,
        long totalBytes,
        ResumeValidator validator,
        CancellationToken cancellationToken = default)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Request ID is required.", nameof(requestId));
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(validator);
        if (totalBytes <= 0) throw new ArgumentOutOfRangeException(nameof(totalBytes));

        await using var requestLock = await AcquireRequestLockAsync(requestId, cancellationToken).ConfigureAwait(false);
        EnsureRootIsNotLinkOrReparsePoint();

        var safeHost = host.Trim().ToLowerInvariant();
        if (safeHost.Contains('/') || safeHost.Contains('\\') || safeHost.Contains('@') ||
            safeHost.Contains('?') || safeHost.Contains('#'))
            throw new ArgumentException("Host metadata is invalid.", nameof(host));

        var state = new PartialDownloadState(requestId, safeHost,
            SafeDownloadWriter.SanitizeFileName(fileName), 0, totalBytes, validator, DateTimeOffset.UtcNow);

        var partPath = GetPartialPath(requestId);
        var metadataPath = GetMetadataPath(requestId);
        EnsureNotSymbolicLink(partPath);
        EnsureNotSymbolicLink(metadataPath);
        if (File.Exists(partPath) || File.Exists(metadataPath))
            throw new IOException("A partial download with this request ID already exists.");

        await using (var part = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.Asynchronous))
        {
            SetPrivateFilePermissions(partPath);
            await part.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await SaveMetadataAsync(state, cancellationToken).ConfigureAwait(false);
            return state;
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    public async Task<PartialDownloadState> AppendValidatedAsync(
        PartialDownloadState state,
        ValidatedContentRange range,
        Stream responseContent,
        long maximumBytes,
        CancellationToken cancellationToken = default,
        IProgress<DownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(responseContent);
        if (!responseContent.CanRead) throw new ArgumentException("Response stream must be readable.", nameof(responseContent));
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (range.Start != state.BytesReceived || range.Total != state.TotalBytes)
            throw new InvalidDataException("Validated range does not match the stored partial state.");
        if (range.Length > maximumBytes - state.BytesReceived)
            throw new InvalidDataException("Partial download exceeds the configured size limit.");

        await using var requestLock = await AcquireRequestLockAsync(state.RequestId, cancellationToken).ConfigureAwait(false);
        var current = await LoadCoreAsync(state.RequestId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Partial download state no longer exists.");
        if (current != state)
            throw new InvalidDataException("Partial download state is stale; reload it before appending.");

        var partPath = GetPartialPath(state.RequestId);
        EnsureNotSymbolicLink(partPath);
        if (!File.Exists(partPath) || new FileInfo(partPath).Length != state.BytesReceived)
            throw new InvalidDataException("Partial file length does not match its metadata.");

        long receivedFromResponse = 0;
        var buffer = new byte[64 * 1024];
        await using var destination = new FileStream(partPath, FileMode.Append, FileAccess.Write,
            FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);

        while (receivedFromResponse < range.Length)
        {
            var read = await responseContent.ReadAsync(
                buffer.AsMemory(0, (int)Math.Min(buffer.Length, range.Length - receivedFromResponse)),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("Server sent fewer bytes than the validated Content-Range.");
            if (read > range.Length - receivedFromResponse)
                throw new InvalidDataException("Server sent more bytes than the validated Content-Range.");

            // Do not commit the final chunk until EOF confirms the body
            // contains exactly the advertised range. Otherwise a later local
            // publish could mistake an overlong response for a complete file.
            if (receivedFromResponse + read == range.Length)
            {
                var extra = new byte[1];
                if (await responseContent.ReadAsync(extra.AsMemory(), cancellationToken).ConfigureAwait(false) != 0)
                    throw new InvalidDataException("Server sent more bytes than the validated Content-Range.");
            }

            var previousBytes = current.BytesReceived;
            try
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                var updated = current with
                {
                    BytesReceived = checked(previousBytes + read),
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                await SaveMetadataAsync(updated, CancellationToken.None).ConfigureAwait(false);
                current = updated;
                receivedFromResponse += read;
            }
            catch
            {
                destination.SetLength(previousBytes);
                await destination.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            try { progress?.Report(new DownloadProgress(current.BytesReceived, current.TotalBytes)); }
            catch { /* Progress observers must not affect transfer integrity. */ }
        }

        return current;
    }

    /// <summary>
    /// Streams a fresh HTTP representation into private partial storage and
    /// commits progress after each bounded chunk. Bytes committed before a
    /// transport failure or cancellation remain available for an in-session
    /// resume; an uncommitted chunk is rolled back.
    /// </summary>
    public async Task<PartialDownloadState> AppendStreamedAsync(
        PartialDownloadState state,
        Stream responseContent,
        long maximumBytes,
        CancellationToken cancellationToken = default,
        IProgress<DownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(responseContent);
        if (!responseContent.CanRead)
            throw new ArgumentException("Response stream must be readable.", nameof(responseContent));
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (state.BytesReceived < 0 || state.TotalBytes <= state.BytesReceived ||
            state.TotalBytes > maximumBytes)
            throw new InvalidDataException("Partial download bounds are invalid.");

        await using var requestLock = await AcquireRequestLockAsync(state.RequestId, cancellationToken).ConfigureAwait(false);
        var diskState = await LoadCoreAsync(state.RequestId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Partial download state no longer exists.");
        if (diskState != state)
            throw new InvalidDataException("Partial download state is stale; reload it before appending.");

        var partPath = GetPartialPath(state.RequestId);
        EnsureNotSymbolicLink(partPath);
        if (!File.Exists(partPath) || new FileInfo(partPath).Length != state.BytesReceived)
            throw new InvalidDataException("Partial file length does not match its metadata.");

        var current = state;
        var buffer = new byte[64 * 1024];
        await using var destination = new FileStream(partPath, FileMode.Append, FileAccess.Write,
            FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);

        while (true)
        {
            var read = await responseContent.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) return current;
            if (read > current.TotalBytes - current.BytesReceived)
                throw new InvalidDataException("Server sent more bytes than the declared representation length.");

            var previousBytes = current.BytesReceived;
            try
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                var updated = current with
                {
                    BytesReceived = checked(previousBytes + read),
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                await SaveMetadataAsync(updated, CancellationToken.None).ConfigureAwait(false);
                current = updated;
            }
            catch
            {
                destination.SetLength(previousBytes);
                await destination.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            progress?.Report(new DownloadProgress(current.BytesReceived, current.TotalBytes));
        }
    }

    public async Task<PartialDownloadState?> LoadAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        await using var requestLock = await AcquireRequestLockAsync(requestId, cancellationToken).ConfigureAwait(false);
        return await LoadCoreAsync(requestId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PartialDownloadState?> LoadCoreAsync(Guid requestId, CancellationToken cancellationToken)
    {
        EnsureRootIsNotLinkOrReparsePoint();
        var metadataPath = GetMetadataPath(requestId);
        var partPath = GetPartialPath(requestId);
        EnsureNotSymbolicLink(metadataPath);
        EnsureNotSymbolicLink(partPath);
        if (!File.Exists(metadataPath) || !File.Exists(partPath)) return null;

        await using var input = new FileStream(metadataPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var state = await JsonSerializer.DeserializeAsync<PartialDownloadState>(
            input, JsonOptions, cancellationToken).ConfigureAwait(false);
        if (state is null || state.RequestId != requestId ||
            string.IsNullOrWhiteSpace(state.Host) ||
            string.IsNullOrWhiteSpace(state.FileName) ||
            state.FileName != SafeDownloadWriter.SanitizeFileName(state.FileName) ||
            state.Validator is null ||
            state.BytesReceived < 0 || state.TotalBytes <= 0 ||
            state.BytesReceived > state.TotalBytes ||
            new FileInfo(partPath).Length != state.BytesReceived)
            throw new InvalidDataException("Partial download metadata is invalid or inconsistent.");

        try
        {
            _ = new ResumeValidator(state.Validator.HeaderName, state.Validator.Value);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Partial download validator metadata is invalid.", exception);
        }
        return state;
    }

    /// <summary>Indicates whether both files for a partial transfer are present.</summary>
    /// <remarks>This is a UI hint only; LoadAsync performs full integrity and link validation.</remarks>
    public bool HasPartial(Guid requestId)
    {
        EnsureRootIsNotLinkOrReparsePoint();
        var partialPath = GetPartialPath(requestId);
        var metadataPath = GetMetadataPath(requestId);
        EnsureNotSymbolicLink(partialPath);
        EnsureNotSymbolicLink(metadataPath);
        return File.Exists(partialPath) && File.Exists(metadataPath);
    }

    public void Delete(Guid requestId)
    {
        EnsureRootIsNotLinkOrReparsePoint();
        using var requestLock = AcquireRequestLock(requestId);
        TryDelete(GetPartialPath(requestId));
        TryDelete(GetMetadataPath(requestId));
    }

    private string GetLockPath(Guid requestId) =>
        Path.Combine(_root, $".darkdl-{requestId:N}.lock");

    private async Task<FileStream> AcquireRequestLockAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var path = GetLockPath(requestId);
        EnsureRootIsNotLinkOrReparsePoint();
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                EnsureNotSymbolicLink(path);
                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.Asynchronous);
                SetPrivateFilePermissions(path);
                return stream;
            }
            catch (IOException) when (attempt < 100)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private FileStream AcquireRequestLock(Guid requestId)
    {
        var path = GetLockPath(requestId);
        EnsureRootIsNotLinkOrReparsePoint();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                EnsureNotSymbolicLink(path);
                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.None);
                SetPrivateFilePermissions(path);
                return stream;
            }
            catch (IOException) when (attempt < 100)
            {
                Thread.Sleep(50);
            }
        }
    }

    private async Task SaveMetadataAsync(PartialDownloadState state, CancellationToken cancellationToken)
    {
        EnsureRootIsNotLinkOrReparsePoint();
        var path = GetMetadataPath(state.RequestId);
        EnsureNotSymbolicLink(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                SetPrivateFilePermissions(temporary);
                await JsonSerializer.SerializeAsync(output, state, JsonOptions, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { TryDelete(temporary); }
    }

    private static void SetPrivateFilePermissions(string path)
    {
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static void EnsureNotSymbolicLink(string path)
    {
        FileSystemInfo info = new FileInfo(path);
        info.Refresh();
        if (info.LinkTarget is not null ||
            (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new System.Security.SecurityException("Private partial-download files must not be links or reparse points.");
    }

    private void TryDelete(string path)
    {
        try
        {
            EnsureRootIsNotLinkOrReparsePoint();
            FileSystemInfo info = new FileInfo(path);
            info.Refresh();
            if (!info.Exists && info.LinkTarget is null)
                return;

            var isLink = info.LinkTarget is not null ||
                (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0);
            if (isLink)
            {
                if (info.Exists && (info.Attributes & FileAttributes.Directory) != 0)
                    Directory.Delete(path, recursive: false);
                else
                    File.Delete(path);
                return;
            }

            if (info.Exists && (info.Attributes & FileAttributes.Directory) == 0)
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void EnsureRootIsNotLinkOrReparsePoint()
    {
        FileSystemInfo info = new DirectoryInfo(_root);
        info.Refresh();
        if (!info.Exists || info.LinkTarget is not null ||
            (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new System.Security.SecurityException("The partial-download directory must not be a link or reparse point.");
    }
}
