using DarkDownloader.Core.Storage;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class AnchoredDirectoryTests
{
    [Fact]
    public void EnumerateEntriesCanBeRepeatedWithoutLosingEntries()
    {
        var root = NewPath("darkdl-anchored-root");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "item.txt"), "data");

        try
        {
            using var directory = AnchoredDirectory.Open(root);
            Assert.Contains("item.txt", directory.EnumerateEntries());
            Assert.Contains("item.txt", directory.EnumerateEntries());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void DeleteFileRemovesSymbolicLinkWithoutTouchingTarget()
    {
        var root = NewPath("darkdl-anchored-root");
        var target = NewPath("darkdl-anchored-target");
        Directory.CreateDirectory(root);
        File.WriteAllText(target, "external target");

        try
        {
            SymbolicLinkTestHelper.CreateFile(Path.Combine(root, "link"), target);
            using var directory = AnchoredDirectory.Open(root);
            directory.DeleteFile("link");

            Assert.False(EntryExists(Path.Combine(root, "link")));
            Assert.Equal("external target", File.ReadAllText(target));
        }
        finally
        {
            DeleteEntry(Path.Combine(root, "link"));
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (File.Exists(target)) File.Delete(target);
        }
    }

    [Fact]
    public void OpenDirectoryRejectsSymbolicLinkToOutside()
    {
        var root = NewPath("darkdl-anchored-root");
        var target = NewPath("darkdl-anchored-target");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "external target");

        try
        {
            SymbolicLinkTestHelper.CreateDirectory(Path.Combine(root, "link"), target);
            using var directory = AnchoredDirectory.Open(root);
            Assert.Throws<System.Security.SecurityException>(() => { _ = directory.OpenDirectory("link"); });
            Assert.Equal("external target", File.ReadAllText(Path.Combine(target, "keep.txt")));
        }
        finally
        {
            DeleteEntry(Path.Combine(root, "link"));
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void IsRegularFileEntryRejectsSymbolicLinkButAcceptsRegularFile()
    {
        var root = NewPath("darkdl-anchored-root");
        var target = NewPath("darkdl-anchored-target");
        Directory.CreateDirectory(root);
        File.WriteAllText(target, "external target");
        File.WriteAllText(Path.Combine(root, "regular.txt"), "regular");

        try
        {
            SymbolicLinkTestHelper.CreateFile(Path.Combine(root, "link"), target);
            using var directory = AnchoredDirectory.Open(root);
            Assert.True(directory.IsRegularFileEntry("regular.txt"));
            Assert.False(directory.IsRegularFileEntry("link"));
            Assert.Equal("external target", File.ReadAllText(target));
        }
        finally
        {
            DeleteEntry(Path.Combine(root, "link"));
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (File.Exists(target)) File.Delete(target);
        }
    }

    [Fact]
    public void DeleteAfterRootPathReplacementRemainsConfinedToOpenedDirectory()
    {
        var root = NewPath("darkdl-anchored-root");
        var movedRoot = root + "-moved";
        var outside = NewPath("darkdl-anchored-outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(root, "item.txt"), "pinned directory item");
        File.WriteAllText(Path.Combine(outside, "item.txt"), "external target");

        try
        {
            using var directory = AnchoredDirectory.Open(root);
            Directory.Move(root, movedRoot);
            SymbolicLinkTestHelper.CreateDirectory(root, outside);

            directory.DeleteFile("item.txt");

            Assert.False(File.Exists(Path.Combine(movedRoot, "item.txt")));
            Assert.Equal("external target", File.ReadAllText(Path.Combine(outside, "item.txt")));
        }
        finally
        {
            DeleteEntry(root);
            if (Directory.Exists(movedRoot)) Directory.Delete(movedRoot, recursive: true);
            if (Directory.Exists(outside)) Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void DeleteDirectoryDoesNotRecursivelyRemoveUnexpectedContents()
    {
        var root = NewPath("darkdl-anchored-root");
        var child = Path.Combine(root, "unexpected");
        Directory.CreateDirectory(Path.Combine(child, "nested"));
        var keep = Path.Combine(child, "nested", "keep.txt");
        File.WriteAllText(keep, "keep");

        try
        {
            using var directory = AnchoredDirectory.Open(root);
            Assert.Throws<IOException>(() => { directory.DeleteDirectory("unexpected"); });
            Assert.Equal("keep", File.ReadAllText(keep));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("nested/item")]
    [InlineData("nested\\item")]
    [InlineData("/tmp/outside")]
    public void RejectsNamesThatAreNotSingleRelativeComponents(string name)
    {
        var root = NewPath("darkdl-anchored-root");
        Directory.CreateDirectory(root);
        try
        {
            using var directory = AnchoredDirectory.Open(root);
            Assert.Throws<ArgumentException>(() => { directory.DeleteFile(name); });
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static string NewPath(string prefix) =>
        Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));

    private static bool EntryExists(string path)
    {
        FileSystemInfo info = new FileInfo(path);
        info.Refresh();
        return info.Exists || info.LinkTarget is not null;
    }

    private static void DeleteEntry(string path)
    {
        FileSystemInfo info = new DirectoryInfo(path);
        info.Refresh();
        if (info.LinkTarget is not null ||
            (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            if ((info.Attributes & FileAttributes.Directory) != 0)
                Directory.Delete(path, recursive: false);
            else
                File.Delete(path);
        }
        else if (Directory.Exists(path))
            Directory.Delete(path, recursive: false);
        else if (File.Exists(path))
            File.Delete(path);
    }

}