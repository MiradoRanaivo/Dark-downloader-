using System.Net;
using DarkDownloader.Core.Networking;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class PartialContentValidatorTests
{
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Headers(
        params (string Name, string Value)[] values) =>
        values.ToDictionary(x => x.Name,
            x => (IReadOnlyList<string>)new[] { x.Value }, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void AcceptsMatching206RangeAndStrongEtag()
    {
        var result = PartialContentValidator.Validate(
            HttpStatusCode.PartialContent,
            Headers(("Content-Range", "bytes 100-199/500"),
                ("Content-Length", "100"), ("ETag", "\"v1\"")),
            100, new ResumeValidator("ETag", "\"v1\""));

        Assert.Equal(100, result.Start);
        Assert.Equal(199, result.End);
        Assert.Equal(500, result.Total);
        Assert.Equal(100, result.Length);
    }

    [Fact]
    public void Rejects200InsteadOfAppendingFullResponse()
    {
        Assert.Throws<InvalidDataException>(() => PartialContentValidator.Validate(
            HttpStatusCode.OK,
            Headers(("Content-Range", "bytes 100-199/500"), ("ETag", "\"v1\"")),
            100, new ResumeValidator("ETag", "\"v1\"")));
    }

    [Theory]
    [InlineData("bytes 99-199/500", 100, "\"v1\"", "range starts at wrong offset")]
    [InlineData("bytes 100-199/500", 100, "\"v2\"", "validator changed")]
    [InlineData("bytes 100-199/500", 100, "\"v1\"", "length mismatch")]
    public void RejectsInconsistentPartialResponses(string contentRange, long offset, string etag, string reason)
    {
        var headers = reason == "length mismatch"
            ? Headers(("Content-Range", contentRange), ("Content-Length", "99"), ("ETag", etag))
            : Headers(("Content-Range", contentRange), ("Content-Length", "100"), ("ETag", etag));

        Assert.Throws<InvalidDataException>(() => PartialContentValidator.Validate(
            HttpStatusCode.PartialContent, headers, offset, new ResumeValidator("ETag", "\"v1\"")));
    }

    [Fact]
    public void RejectsWeakEtagsAndUnsupportedValidators()
    {
        Assert.Throws<ArgumentException>(() => new ResumeValidator("ETag", "W/\"weak\""));
        Assert.Throws<ArgumentException>(() => new ResumeValidator("X-Other", "value"));
    }

    [Fact]
    public void RejectsAmbiguousContentRange()
    {
        Assert.Throws<InvalidDataException>(() => PartialContentValidator.Validate(
            HttpStatusCode.PartialContent,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Range"] = new[] { "bytes 100-199/500", "bytes 100-199/500" },
                ["ETag"] = new[] { "\"v1\"" }
            },
            100, new ResumeValidator("ETag", "\"v1\"")));
    }
}
