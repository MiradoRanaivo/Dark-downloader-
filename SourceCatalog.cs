using System.Text.Json;

namespace ControlledVideoApp;

public sealed class SourceCatalog
{
    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly HashSet<string> _hosts;

    public SourceCatalog(string filePath)
    {
        _filePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        if (!File.Exists(filePath))
        {
            _hosts = new HashSet<string>(StringComparer.Ordinal);
            return;
        }

        var storedHosts = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(filePath))
            ?? throw new InvalidDataException("La liste des sources approuvées est illisible.");
        _hosts = storedHosts
            .Select(UrlPolicy.NormalizeSourceHost)
            .ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<string> GetHosts()
    {
        lock (_gate)
        {
            return _hosts.Order(StringComparer.Ordinal).ToArray();
        }
    }

    public bool Contains(string host)
    {
        lock (_gate)
        {
            return _hosts.Contains(host);
        }
    }

    public void Add(string host)
    {
        lock (_gate)
        {
            if (_hosts.Add(host))
            {
                Save();
            }
        }
    }

    public void Remove(string host)
    {
        lock (_gate)
        {
            if (_hosts.Remove(host))
            {
                Save();
            }
        }
    }

    private void Save()
    {
        var temporaryPath = $"{_filePath}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_hosts.Order(StringComparer.Ordinal)));
        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
