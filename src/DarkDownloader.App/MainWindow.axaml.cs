using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DarkDownloader.Core.Downloads;

namespace DarkDownloader.App;

public sealed class QueueRow
{
    public Guid Id { get; init; }
    public string Host { get; init; } = "";
    public string Status { get; init; } = "";
    public string FileName { get; init; } = "Awaiting source approval";
    public string RouteLabel { get; init; } = "";
}

public partial class MainWindow : Window
{
    private readonly DownloadQueue _queue = new();
    private readonly ApprovedHostRegistry _approvals = new();
    private readonly DownloadRuntime _runtime;
    private readonly ObservableCollection<QueueRow> _rows = new();

    public MainWindow()
    {
        InitializeComponent();
        var destination = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Dark Downloader");
        _runtime = DownloadRuntime.CreateDirect(_queue, _approvals, destination,
            maximumBytes: 10L * 1024 * 1024 * 1024);
        QueueList.ItemsSource = _rows;
        Closed += (_, _) => _runtime.Dispose();
    }

    private void OnAddClicked(object? sender, RoutedEventArgs e)
    {
        var value = UrlBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            StatusText.Text = "Enter a URL first.";
            return;
        }

        try
        {
            var item = _queue.Submit(value);
            _rows.Insert(0, ToRow(item));
            QueueCount.Text = $"{_rows.Count} item(s)";
            UrlBox.Text = "";
            StatusText.Text = item.IsOnion
                ? "Onion source queued. Tor is not yet wired to this UI; Direct download is unavailable."
                : "URL validated and queued. Approve its exact hostname before downloading.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"URL rejected: {ex.Message}";
        }
        UpdateSelectionButtons();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdateSelectionButtons();

    private void UpdateSelectionButtons()
    {
        var selected = QueueList.SelectedItem as QueueRow;
        if (selected is null)
        {
            ApproveButton.IsEnabled = false;
            DenyButton.IsEnabled = false;
            DownloadButton.IsEnabled = false;
            return;
        }

        var item = _queue.Get(selected.Id);
        ApproveButton.IsEnabled = item.Status == DownloadStatus.Pending && !item.IsOnion;
        DenyButton.IsEnabled = item.Status == DownloadStatus.Pending;
        DownloadButton.IsEnabled = item.Status == DownloadStatus.Approved && !item.IsOnion;
    }

    private void OnApproveClicked(object? sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItem is not QueueRow selected) return;
        try
        {
            _approvals.Approve(selected.Host);
            var approved = _queue.Approve(selected.Id, _approvals);
            ReplaceRow(approved);
            StatusText.Text = $"Approved exact host: {approved.Host}. Ready for explicit download.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            StatusText.Text = $"Approval refused: {ex.Message}";
        }
        UpdateSelectionButtons();
    }

    private void OnDenyClicked(object? sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItem is not QueueRow selected) return;
        try
        {
            var denied = _queue.Deny(selected.Id);
            ReplaceRow(denied);
            StatusText.Text = $"Request denied for {denied.Host}.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
        {
            StatusText.Text = $"Unable to deny request: {ex.Message}";
        }
        UpdateSelectionButtons();
    }

    private async void OnDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItem is not QueueRow selected) return;
        DownloadButton.IsEnabled = false;
        ApproveButton.IsEnabled = false;
        DenyButton.IsEnabled = false;
        StatusText.Text = $"Connecting to {selected.Host} using Direct HTTPS…";
        try
        {
            var stored = await _runtime.Engine.DownloadAsync(selected.Id);
            ReplaceRow(_queue.Get(selected.Id));
            StatusText.Text = $"Completed: {stored.FileName} · {stored.BytesWritten:N0} bytes · SHA-256 {stored.Sha256}";
        }
        catch (Exception ex)
        {
            ReplaceRow(_queue.Get(selected.Id));
            StatusText.Text = $"Download failed: {ex.Message}";
        }
        UpdateSelectionButtons();
    }

    private void ReplaceRow(DownloadRequest item)
    {
        var index = -1;
        for (var i = 0; i < _rows.Count; i++)
            if (_rows[i].Id == item.Id) { index = i; break; }
        if (index >= 0) _rows[index] = ToRow(item);
    }

    private static QueueRow ToRow(DownloadRequest item) => new()
    {
        Id = item.Id,
        Host = item.Host,
        Status = item.Status.ToString(),
        FileName = item.FileName ?? "Awaiting source approval",
        RouteLabel = item.IsOnion ? "Tor not configured" : "Direct HTTPS"
    };
}