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

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}