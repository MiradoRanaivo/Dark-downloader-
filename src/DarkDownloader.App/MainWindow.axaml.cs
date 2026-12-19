using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DarkDownloader.Core.Downloads;

namespace DarkDownloader.App;

public sealed class QueueRow
{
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
            _rows.Insert(0, new QueueRow
            {
                Host = item.Host,
                Status = item.Status.ToString(),
                RouteLabel = item.IsOnion ? "Tor required" : "Route not selected"
            });
            QueueCount.Text = $"{_rows.Count} item(s)";
            UrlBox.Text = "";
            StatusText.Text = "URL validated and queued. Approval and route selection are required before any connection.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"URL rejected: {ex.Message}";
        }
    }
}
