using System.Text.Json;

namespace ControlledVideoApp;

public sealed class AuditLog(string filePath)
{
    private readonly object _gate = new();

    public void Write(string action, string host, Guid? requestId)
    {
        var entry = new AuditEntry(DateTimeOffset.UtcNow, action, host, requestId);
        lock (_gate)
        {
            File.AppendAllText(filePath, JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
    }

    private sealed record AuditEntry(DateTimeOffset Timestamp, string Action, string Host, Guid? RequestId);
}
