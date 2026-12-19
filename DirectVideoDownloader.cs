using System.Net;
using System.Net.Sockets;

namespace ControlledVideoApp;

public sealed class DirectVideoDownloader(string downloadDirectory, SourceCatalog sources)
{
    private const long MaximumBytes = 2L * 1024 * 1024 * 1024;

    public async Task<string> DownloadAsync(DownloadRequest request, CancellationToken cancellationToken)
    {
        var inspected = UrlPolicy.Inspect(request.Url);
        if (!sources.Contains(inspected.Host))
        {
            throw new InvalidOperationException("La source n’est plus dans la liste d’autorisation.");
        }

        using var handler = inspected.IsOnion ? CreateOnionHandler(inspected.Uri) : CreatePublicHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var response = await client.GetAsync(
            inspected.Uri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException("La source doit répondre directement avec HTTP 200; les redirections sont refusées.");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var extension = ExtensionFor(mediaType);
        if (extension is null)
        {
            throw new InvalidOperationException("Seuls les fichiers vidéo directs de types reconnus sont téléchargés.");
        }

        if (response.Content.Headers.ContentLength is > MaximumBytes)
        {
            throw new InvalidOperationException("Le fichier dépasse la limite de 2 Gio.");
        }

        var fileName = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}{extension}";
        var filePath = Path.Combine(downloadDirectory, fileName);
        var completed = false;
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            var buffer = new byte[64 * 1024];
            long totalBytes = 0;
            while (true)
            {
                var bytesRead = await input.ReadAsync(buffer, cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytes += bytesRead;
                if (totalBytes > MaximumBytes)
                {
                    throw new InvalidOperationException("Le fichier dépasse la limite de 2 Gio.");
                }

                await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }

            completed = true;
            return fileName;
        }
        finally
        {
            if (!completed && File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
    }

    private static SocketsHttpHandler CreatePublicHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = ConnectToPublicAddressAsync
    };

    private static SocketsHttpHandler CreateOnionHandler(Uri uri)
    {
        var proxy = WebRequest.DefaultWebProxy;
        if (proxy is null || proxy.IsBypassed(uri) || proxy.GetProxy(uri) == uri)
        {
            throw new InvalidOperationException(
                "Les liens onion nécessitent un proxy système HTTP configuré, par exemple un proxy local relié à Tor.");
        }

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = true,
            Proxy = proxy
        };
    }

    private static async ValueTask<Stream> ConnectToPublicAddressAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);

        if (addresses.Length == 0 || addresses.Any(address => !UrlPolicy.IsPublicAddress(address)))
        {
            throw new HttpRequestException("Le nom d’hôte ne se résout pas uniquement vers des adresses publiques.");
        }

        SocketException? lastSocketError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException exception)
            {
                lastSocketError = exception;
                socket.Dispose();
            }
        }

        throw new HttpRequestException("Impossible de joindre la source vidéo.", lastSocketError);
    }

    private static string? ExtensionFor(string? mediaType) => mediaType?.ToLowerInvariant() switch
    {
        "video/mp4" => ".mp4",
        "video/webm" => ".webm",
        "video/x-matroska" => ".mkv",
        "video/quicktime" => ".mov",
        "video/x-msvideo" => ".avi",
        "video/x-ms-wmv" => ".wmv",
        "video/mpeg" => ".mpg",
        "video/3gpp" => ".3gp",
        "video/ogg" => ".ogv",
        _ => null
    };
}
