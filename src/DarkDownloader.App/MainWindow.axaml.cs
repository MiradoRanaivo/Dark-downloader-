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
    private readonly ObservableCollection<QueueRow> _rows = new();

    public MainWindow()
    {
        InitializeComponent();
        QueueList.ItemsSource = _rows;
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
            StatusText.Text = "URL validated and queued. Select it to approve or deny this exact hostname.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"URL rejected: {ex.Message}";
        }
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var selected = QueueList.SelectedItem as QueueRow;
        var canDecide = selected is not null &&
            _queue.Get(selected.Id).Status == DownloadStatus.Pending;
        ApproveButton.IsEnabled = canDecide;
        DenyButton.IsEnabled = canDecide;
    }

    private void OnApproveClicked(object? sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItem is not QueueRow selected) return;
        try
        {
            var approved = _queue.Approve(selected.Id, new ExactHostApproval(selected.Host));
            ReplaceRow(approved);
            StatusText.Text = $"Approved exact host: {approved.Host}. No connection has been started.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            StatusText.Text = $"Approval refused: {ex.Message}";
        }
        OnSelectionChanged(this, new SelectionChangedEventArgs(
            Avalonia.Controls.Primitives.SelectableItemsControl.SelectionChangedEvent,
            Array.Empty<object>(), Array.Empty<object>()));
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
        OnSelectionChanged(this, new SelectionChangedEventArgs(
            Avalonia.Controls.Primitives.SelectableItemsControl.SelectionChanged,
            Array.Empty<object>(), Array.Empty<object>()));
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
        RouteLabel = item.IsOnion ? "Tor required" : "Route not selected"
    };

    private sealed class ExactHostApproval(string host) : ISourceApproval
    {
        public bool Contains(string normalizedHost) =>
            string.Equals(host, normalizedHost, StringComparison.OrdinalIgnoreCase);
    }
}
