using System.Security.Cryptography;
using System.Text;
using DarkDownloader.Core.Downloads;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class SafeDownloadWriterTests
{
    [Fact]
    public async Task WritesFileAndReturnsSha256()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Encoding.UTF8.GetBytes("safe download content");
            await using var input = new MemoryStream(bytes);
            var result = await new SafeDownloadWriter(root).WriteAsync(input, "report.txt", 1024);

            Assert.Equal("report.txt", result.FileName);
            Assert.Equal(bytes.Length, result.BytesWritten);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), result.Sha256);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(result.FullPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReportsActualBytesWrittenAndPercentage()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var reports = new List<DownloadProgress>();
            var progress = new InlineProgress<DownloadProgress>(reports.Add);
            await using var input = new MemoryStream(new byte[128 * 1024]);

            var result = await new SafeDownloadWriter(root).WriteAsync(
                input, "progress.bin", 256 * 1024, progress: progress, totalBytes: 128 * 1024);

            Assert.Equal(128 * 1024, result.BytesWritten);
            Assert.NotEmpty(reports);
            Assert.Equal(128 * 1024, reports[^1].BytesReceived);
            Assert.Equal(100d, reports[^1].Percentage);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NeverOverwritesExistingFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "data.bin"), "existing");
            await using var input = new MemoryStream(Encoding.UTF8.GetBytes("new"));
            var result = await new SafeDownloadWriter(root).WriteAsync(input, "data.bin", 100);

            Assert.Equal("data (1).bin", result.FileName);
            Assert.Equal("existing", await File.ReadAllTextAsync(Path.Combine(root, "data.bin")));
            Assert.Equal("new", await File.ReadAllTextAsync(result.FullPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsOversizedStreamAndRemovesTemporaryFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var input = new MemoryStream(new byte[20]);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new SafeDownloadWriter(root).WriteAsync(input, "large.bin", 10));
            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(5L)]
    [InlineData(3L)]
    public async Task RejectsBodyWhoseLengthDoesNotMatchDeclaredContentLength(long declaredLength)
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var input = new MemoryStream(new byte[] { 1, 2, 3, 4 });
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new SafeDownloadWriter(root).WriteAsync(
                    input, "incomplete.bin", 100, totalBytes: declaredLength));

            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
    [Theory]
    [InlineData("../escape.txt", ".._escape.txt")]
    [InlineData("folder\\secret.txt", "folder_secret.txt")]
    [InlineData("CON.txt", "_CON.txt")]
    public void SanitizesUntrustedNames(string input, string expected)
    {
        Assert.Equal(expected, SafeDownloadWriter.SanitizeFileName(input));
    }

    [Fact]
    public async Task PublishedDownloadIsOwnerOnlyOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var input = new MemoryStream(new byte[] { 1, 2, 3 });
            var result = await new SafeDownloadWriter(root).WriteAsync(input, "private.bin", 100);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(result.FullPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentWritesWithSameNameReceiveUniqueFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var writer = new SafeDownloadWriter(root);
            var writes = Enumerable.Range(0, 12).Select(async index =>
            {
                var bytes = Encoding.UTF8.GetBytes($"payload-{index}");
                await using var input = new MemoryStream(bytes);
                return await writer.WriteAsync(input, "shared.bin", 1024);
            });

            var results = await Task.WhenAll(writes);

            Assert.Equal(12, results.Select(result => result.FileName).Distinct(StringComparer.Ordinal).Count());
            var contents = await Task.WhenAll(results.Select(result => File.ReadAllTextAsync(result.FullPath)));
            var expected = Enumerable.Range(0, 12).Select(index => $"payload-{index}");
            Assert.Equal(expected.OrderBy(value => value), contents.OrderBy(value => value));
            Assert.Empty(Directory.EnumerateFiles(root, ".darkdl-reserve-*"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsSymbolicLinkAsPartialSourceOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        var source = Path.Combine(Path.GetTempPath(), $"darkdl-source-{Guid.NewGuid():N}.bin");
        var link = Path.Combine(Path.GetTempPath(), $"darkdl-link-{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllTextAsync(source, "partial");
            File.CreateSymbolicLink(link, source);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new SafeDownloadWriter(root).PublishPartialAsync(link, "published.bin", 7, 100));
        }
        finally
        {
            if (File.Exists(link)) File.Delete(link);
            if (File.Exists(source)) File.Delete(source);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}