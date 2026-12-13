using DSViewMCP.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DSViewMCP.App.Pages;

public sealed partial class DashboardPage : Page
{
    public DashboardPage()
    {
        InitializeComponent();
        ActivityView.ItemsSource = App.Host.Activity;
        RecentList.ItemsSource = App.Host.RecentCaptures;
        App.Host.StatusChanged += OnHostChanged;
        App.Host.ActivityChanged += OnHostChanged;
        App.Host.CaptureSaved += OnCaptureSaved;
        Unloaded += DashboardPage_Unloaded;
        Refresh();
    }

    public void Refresh()
    {
        var status = App.Host.LastStatus;

        if (status is null)
        {
            McpStateText.Text = "Starting…";
            McpDetailText.Text = "Waiting for the MCP host";
            DsViewStateText.Text = "Checking…";
            DsViewDetailText.Text = "—";
            CaptureCountText.Text = "—";
            LastCaptureText.Text = "";
            return;
        }

        McpStateText.Text = status.McpRunning ? "Listening" : "Offline";
        McpDot.Fill = new SolidColorBrush(status.McpRunning ? Color.FromArgb(255, 99, 230, 153) : Color.FromArgb(255, 255, 99, 99));
        McpDetailText.Text = status.McpUrl.Replace("http://", "", StringComparison.OrdinalIgnoreCase);
        CaptureCountText.Text = status.CaptureCount.ToString();
        LastCaptureText.Text = status.LastCaptureId is null
            ? "No captures yet"
            : $"Last: {App.Host.RecentCaptures.FirstOrDefault()?.CreatedText ?? status.LastCaptureId}";

        var ds = status.DsView;
        DsViewStateText.Text = ds.Installed ? "Ready" : "Missing";
        DsViewDetailText.Text = ds.Installed
            ? $"{ds.Device ?? "no device"} · {ds.SampleRate ?? "—"}"
            : "Native runtime not found";

        if (status.Warnings.Length > 0)
        {
            StatusInfo.Message = string.Join("  ", status.Warnings);
            StatusInfo.IsOpen = true;
        }
        else
        {
            StatusInfo.IsOpen = false;
        }

        RecentEmptyText.Visibility = App.Host.RecentCaptures.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityEmptyText.Visibility = App.Host.Activity.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHostChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(Refresh);
    }

    private void DashboardPage_Unloaded(object sender, RoutedEventArgs e)
    {
        App.Host.StatusChanged -= OnHostChanged;
        App.Host.ActivityChanged -= OnHostChanged;
        App.Host.CaptureSaved -= OnCaptureSaved;
    }
    private void OnCaptureSaved(object? sender, DSViewMCP.Contracts.CaptureSummary summary)
    {
        DispatcherQueue.TryEnqueue(Refresh);
    }
    private void OpenCapturesPage_Click(object sender, RoutedEventArgs e) => App.Window?.NavigateTo("captures");

    private void RecentList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CaptureRow row)
        {
            CapturesPage.PendingSelectionId = row.Summary.Id;
        }

        App.Window?.NavigateTo("captures");
    }
}




