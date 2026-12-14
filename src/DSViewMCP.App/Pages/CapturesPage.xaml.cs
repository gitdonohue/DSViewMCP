using DSViewMCP.App.Services;
using DSViewMCP.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DSViewMCP.App.Pages;

public sealed partial class CapturesPage : Page
{
    public static string? PendingSelectionId { get; set; }

    private readonly List<CaptureRow> _all = [];
    private CaptureSummary? _selected;
    private bool _loading;

    public CapturesPage()
    {
        InitializeComponent();
        App.Host.CaptureSaved += OnCaptureSaved;
        Unloaded += CapturesPage_Unloaded;
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var captures = await Task.Run(() => App.Host.Controller.ListCaptures(200));
            _all.Clear();
            foreach (var capture in captures)
            {
                _all.Add(new CaptureRow(capture));
            }

            ApplyFilter();
            await SelectPendingOrFirstAsync();
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Could not list captures: " + ex.Message);
        }
    }

    private async Task SelectPendingOrFirstAsync()
    {
        var targetId = PendingSelectionId ?? _selected?.Id;
        PendingSelectionId = null;
        var row = _all.FirstOrDefault(r => string.Equals(r.Summary.Id, targetId, StringComparison.OrdinalIgnoreCase))
                  ?? _all.FirstOrDefault();
        if (row is null)
        {
            ShowEmpty();
            return;
        }

        CaptureList.SelectedItem = row;
        await LoadDetailAsync(row.Summary.Id);
    }

    private void ApplyFilter()
    {
        var filter = SearchBox.Text?.Trim() ?? "";
        var rows = string.IsNullOrEmpty(filter)
            ? _all
            : _all.Where(r =>
                r.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                r.Subtitle.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                r.Summary.Device.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        CaptureList.ItemsSource = rows;
    }

    private async void CaptureList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (CaptureList.SelectedItem is CaptureRow row)
        {
            await LoadDetailAsync(row.Summary.Id);
        }
    }

    private async Task LoadDetailAsync(string captureId)
    {
        _loading = true;
        try
        {
            var detail = await Task.Run(() => App.Host.Controller.GetCapture(captureId, 20_000));
            _selected = detail.Summary;
            DetailEmpty.Visibility = Visibility.Collapsed;
            DetailPanel.Visibility = Visibility.Visible;
            DetailTitle.Text = string.IsNullOrWhiteSpace(detail.Summary.Label) ? detail.Summary.Id : detail.Summary.Label!;
            DetailSubtitle.Text = $"{detail.Summary.CreatedAt.LocalDateTime:MMM d, yyyy HH:mm:ss} · {detail.Summary.Device} · {detail.Summary.OperationMode}{(detail.Summary.Rle ? " · RLE" : "")} · {detail.Summary.ChannelMode} ch";
            DetailRate.Text = detail.Summary.SampleRateLabel;
            DetailWindow.Text = detail.Summary.DurationMs >= 1000
                ? $"{detail.Summary.DurationMs / 1000:0.###} s"
                : $"{detail.Summary.DurationMs:0.###} ms";
            DetailTransitions.Text = detail.Summary.TransitionCount.ToString("N0");
            DetailEdges.Text = detail.Summary.EdgeCount.ToString("N0");
            DetailPreview.SetCapture(detail);
            ChannelsList.ItemsSource = detail.Summary.Channels.Select(c => new ChannelRow(c)).ToList();
            DetailPath.Text = detail.Summary.Directory;
            if (detail.Summary.Warnings.Length > 0)
            {
                DetailWarnings.Text = string.Join("  ", detail.Summary.Warnings);
                DetailWarnings.Visibility = Visibility.Visible;
            }
            else
            {
                DetailWarnings.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Could not load capture: " + ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowEmpty()
    {
        _selected = null;
        DetailEmpty.Visibility = Visibility.Visible;
        DetailPanel.Visibility = Visibility.Collapsed;
    }

    private void OnCaptureSaved(object? sender, CaptureSummary summary)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            await RefreshAsync();
            PendingSelectionId = summary.Id;
            await SelectPendingOrFirstAsync();
        });
    }

    private void CapturesPage_Unloaded(object sender, RoutedEventArgs e)
    {
        App.Host.CaptureSaved -= OnCaptureSaved;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        PageInfo.IsOpen = false;
        await RefreshAsync();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not null)
        {
            ShellHelper.OpenFolder(_selected.Directory);
        }
        else
        {
            ShellHelper.OpenFolder(App.Host.Controller.CaptureDirectory);
        }
    }

    private async void ViewInDsView_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        ViewInDsViewButton.IsEnabled = false;
        ShowInfo(InfoBarSeverity.Informational, "Preparing the capture for DSView...");
        try
        {
            var captureId = _selected.Id;
            var path = await Task.Run(() => App.Host.Controller.OpenCaptureInDsView(captureId));
            ShowInfo(InfoBarSeverity.Success, $"Opened {Path.GetFileName(path)} in DSView.");
            App.Host.AddActivity(new ActivityItem(DateTimeOffset.Now, "tool", $"Opened {captureId} in DSView", "view_in_dsview", null, true));
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Could not open in DSView: " + ex.Message);
        }
        finally
        {
            ViewInDsViewButton.IsEnabled = true;
        }
    }

    private async void ExportVcd_Click(object sender, RoutedEventArgs e) => await ExportAsync("vcd");

    private async void ExportCsv_Click(object sender, RoutedEventArgs e) => await ExportAsync("csv");

    private async Task ExportAsync(string format)
    {
        if (_selected is null)
        {
            return;
        }

        try
        {
            var result = await Task.Run(() => App.Host.Controller.Export(new ExportRequest
            {
                CaptureId = _selected.Id,
                Format = format,
            }));
            ShowInfo(InfoBarSeverity.Success, $"{format.ToUpperInvariant()} written to {result.Path}");
            App.Host.AddActivity(new ActivityItem(DateTimeOffset.Now, "tool", $"Exported {format.ToUpperInvariant()} for {_selected.Id}", "export_capture", null, true));
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Export failed: " + ex.Message);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete capture?",
            Content = $"This removes {_selected.Id} and its files from disk. This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            var id = _selected.Id;
            await Task.Run(() => App.Host.Controller.DeleteCapture(id));
            PageInfo.IsOpen = false;
            _selected = null;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Could not delete capture: " + ex.Message);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ShowInfo(InfoBarSeverity severity, string message)
    {
        PageInfo.Severity = severity;
        PageInfo.Message = message;
        PageInfo.IsOpen = true;
    }
}
