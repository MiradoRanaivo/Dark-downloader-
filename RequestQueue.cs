namespace ControlledVideoApp;

public enum RequestStatus
{
    Pending,
    Approved,
    Denied,
    Downloading,
    Downloaded
}

public sealed record DownloadRequest(
    Guid Id,
    string Url,
    string Host,
    bool IsOnion,
    DateTimeOffset SubmittedAt,
    RequestStatus Status,
    string? FileName);

public sealed class RequestQueue
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, DownloadRequest> _requests = [];

    public IReadOnlyList<DownloadRequest> GetAll()
    {
        lock (_gate)
        {
            return _requests.Values.OrderByDescending(request => request.SubmittedAt).ToArray();
        }
    }

    public DownloadRequest Get(Guid id)
    {
        lock (_gate)
        {
            return GetLocked(id);
        }
    }

    public DownloadRequest Submit(string url)
    {
        var inspected = UrlPolicy.Inspect(url);
        lock (_gate)
        {
            var request = new DownloadRequest(
                Guid.NewGuid(),
                inspected.Uri.AbsoluteUri,
                inspected.Host,
                inspected.IsOnion,
                DateTimeOffset.UtcNow,
                RequestStatus.Pending,
                null);
            _requests.Add(request.Id, request);
            return request;
        }
    }

    public DownloadRequest Approve(Guid id, SourceCatalog sources)
    {
        lock (_gate)
        {
            var request = GetLocked(id);
            if (request.Status != RequestStatus.Pending)
            {
                throw new InvalidOperationException("Seules les demandes en attente peuvent être approuvées.");
            }

            if (!sources.Contains(request.Host))
            {
                throw new InvalidOperationException("Ajoute d’abord le nom d’hôte exact à la liste des sources approuvées.");
            }

            return Set(request with { Status = RequestStatus.Approved });
        }
    }

    public DownloadRequest Deny(Guid id)
    {
        lock (_gate)
        {
            var request = GetLocked(id);
            if (request.Status != RequestStatus.Pending)
            {
                throw new InvalidOperationException("Seules les demandes en attente peuvent être refusées.");
            }

            return Set(request with { Status = RequestStatus.Denied });
        }
    }

    public DownloadRequest BeginDownload(Guid id, SourceCatalog sources)
    {
        lock (_gate)
        {
            var request = GetLocked(id);
            if (request.Status != RequestStatus.Approved)
            {
                throw new InvalidOperationException("La demande doit être approuvée avant le téléchargement.");
            }

            if (!sources.Contains(request.Host))
            {
                throw new InvalidOperationException("La source n’est plus dans la liste d’autorisation.");
            }

            return Set(request with { Status = RequestStatus.Downloading });
        }
    }

    public DownloadRequest CompleteDownload(Guid id, string fileName)
    {
        lock (_gate)
        {
            var request = GetLocked(id);
            if (request.Status != RequestStatus.Downloading)
            {
                throw new InvalidOperationException("Aucun téléchargement n’est en cours pour cette demande.");
            }

            return Set(request with { Status = RequestStatus.Downloaded, FileName = fileName });
        }
    }

    public void FailDownload(Guid id)
    {
        lock (_gate)
        {
            var request = GetLocked(id);
            if (request.Status == RequestStatus.Downloading)
            {
                Set(request with { Status = RequestStatus.Approved });
            }
        }
    }

    private DownloadRequest GetLocked(Guid id) =>
        _requests.TryGetValue(id, out var request)
            ? request
            : throw new KeyNotFoundException("Demande introuvable.");

    private DownloadRequest Set(DownloadRequest request)
    {
        _requests[request.Id] = request;
        return request;
    }
}
