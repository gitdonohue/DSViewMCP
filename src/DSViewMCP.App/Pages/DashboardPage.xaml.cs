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
        var bridge = App.Host.BridgePath;
        BridgePathText.Text = string.IsNullOrWhiteSpace(bridge)
            ? "DsViewMCP.Bridge.exe was not found. Build or publish the bridge next to the app."
            : bridge;
        PipeValueText.Text = status?.PipeName ?? App.Host.Controller.Settings.PipeName;

        if (status is null)
        {
            McpStateText.Text = "Starting…";
            McpDetailText.Text = "Waiting for the API host";
            ClientsText.Text = "—";
            DsViewStateText.Text = "Checking…";
            DsViewDetailText.Text = "—";
            CaptureCountText.Text = "—";
            LastCaptureText.Text = "";
            return;
        }

        McpStateText.Text = status.ApiRunning ? "Listening" : "Starting…";
        McpDot.Fill = new SolidColorBrush(status.ApiRunning ? Color.FromArgb(255, 99, 230, 153) : Color.FromArgb(255, 255, 183, 77));
        McpDetailText.Text = status.PipeName;
        ClientsText.Text = status.ActiveClients.ToString();
        CaptureCountText.Text = status.CaptureCount.ToString();
        LastCaptureText.Text = status.LastCaptureId is null
            ? "No captures yet"
            : $"Last: {App.Host.RecentCaptures.FirstOrDefault()?.CreatedText ?? status.LastCaptureId}";

        var ds = status.DsView;
        DsViewStateText.Text = ds.Installed ? "Ready" : "Missing";
        DsViewDetailText.Text = ds.Installed
            ? $"{ds.Device ?? "no device"} · {ds.SampleRate ?? "—"}"
            : "Native runtime not found";
        DeviceValueText.Text = ds.Device ?? "—";
        RateValueText.Text = ds.SampleRate ?? "—";
        WindowValueText.Text = ds.TimeSpan ?? "—";
        ModeValueText.Text = ds.OperationMode is { } mode
            ? $"{mode}{(ds.State is { Length: > 0 } state && state != "Idle" ? $" · {state}" : "")}"
            : "headless";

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
    private void CaptureNow_Click(object sender, RoutedEventArgs e) => App.Window?.NavigateTo("capture");

    private void Connect_Click(object sender, RoutedEventArgs e) => App.Window?.NavigateTo("connect");

    private void OpenCapturesPage_Click(object sender, RoutedEventArgs e) => App.Window?.NavigateTo("captures");

    private void OpenCaptures_Click(object sender, RoutedEventArgs e) =>
        ShellHelper.OpenFolder(App.Host.Controller.CaptureDirectory);

    private async void ShowDsView_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await App.Host.ShowDsViewAsync();
        }
        catch (Exception ex)
        {
            StatusInfo.Message = ex.Message;
            StatusInfo.Severity = InfoBarSeverity.Error;
            StatusInfo.IsOpen = true;
        }
    }

    private async void CopyConfig_Click(object sender, RoutedEventArgs e)
    {
        ClipboardHelper.Copy(McpConfig.Generic(App.Host.BridgePath));
        var button = (Button)sender;
        button.Content = "Copied";
        await Task.Delay(1500);
        button.Content = "Copy config";
    }

    private void RecentList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CaptureRow row)
        {
            CapturesPage.PendingSelectionId = row.Summary.Id;
        }

        App.Window?.NavigateTo("captures");
    }
}



