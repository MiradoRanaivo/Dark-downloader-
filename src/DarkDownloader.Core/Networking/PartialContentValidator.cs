using System.Globalization;
using System.Net;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// Describes the representation validator recorded with a partial file.
/// Prefer a strong ETag; otherwise use Last-Modified. Never resume without one.
/// </summary>
public sealed record ResumeValidator
{
    public string HeaderName { get; }
    public string Value { get; }

    public ResumeValidator(string headerName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!headerName.Equals("ETag", StringComparison.OrdinalIgnoreCase) &&
            !headerName.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only ETag or Last-Modified can validate a resume.", nameof(headerName));
        if (value.Length > 1024 || value.Contains('\r') || value.Contains('\n'))
            throw new ArgumentException("The resume validator is invalid.", nameof(value));
        if (headerName.Equals("ETag", StringComparison.OrdinalIgnoreCase) &&
            value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A weak ETag cannot safely validate a byte-range resume.", nameof(value));

        HeaderName = headerName.Equals("ETag", StringComparison.OrdinalIgnoreCase) ? "ETag" : "Last-Modified";
        Value = value;
    }
}

/// <summary>Validated byte range metadata for a 206 Partial Content response.</summary>
public sealed record ValidatedContentRange(long Start, long End, long Total)
{
    public long Length => checked(End - Start + 1);
}

/// <summary>
/// Strictly validates a range response before any bytes are appended to a partial file.
/// A 200 response is deliberately not accepted: callers must discard/restart the
/// partial transfer rather than append a full representation to it.
/// </summary>
public static class PartialContentValidator
{
    public static ValidatedContentRange Validate(
        HttpStatusCode statusCode,
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers,
        long expectedStart,
        ResumeValidator validator)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(validator);
        if (expectedStart <= 0) throw new ArgumentOutOfRangeException(nameof(expectedStart));
        if (statusCode != HttpStatusCode.PartialContent)
            throw new InvalidDataException("A resumed request must return HTTP 206 Partial Content.");

        if (!TrySingleHeader(headers, "Content-Range", out var range) ||
            !TryParseContentRange(range, out var parsed))
            throw new InvalidDataException("The response has no valid, unambiguous byte Content-Range.");

        if (parsed.Start != expectedStart)
            throw new InvalidDataException("The returned byte range does not begin at the requested offset.");

        if (!TrySingleHeader(headers, validator.HeaderName, out var actual) ||
            !string.Equals(actual, validator.Value, StringComparison.Ordinal))
            throw new InvalidDataException("The remote representation validator changed; resume is unsafe.");

        if (TrySingleHeader(headers, "Content-Length", out var lengthText))
        {
            if (!long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
                length != parsed.Length)
                throw new InvalidDataException("Content-Length does not match Content-Range.");
        }

        return parsed;
    }

    private static bool TrySingleHeader(
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers, string name, out string value)
    {
        value = string.Empty;
        if (!headers.TryGetValue(name, out var values) || values.Count != 1 ||
            string.IsNullOrWhiteSpace(values[0]))
            return false;
        value = values[0].Trim();
        return true;
    }

    private static bool TryParseContentRange(string value, out ValidatedContentRange range)
    {
        range = null!;
        const string prefix = "bytes ";
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var parts = value[prefix.Length..].Split('/');
        if (parts.Length != 2 || parts[1] == "*") return false;
        var bounds = parts[0].Split('-');
        if (bounds.Length != 2 ||
            !long.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
            !long.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out var end) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var total) ||
            start < 0 || end < start || total <= end)
            return false;
        range = new ValidatedContentRange(start, end, total);
        return true;
    }
}
