using DSViewMCP.App.Services;
using DSViewMCP.Contracts;
using DSViewMCP.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DSViewMCP.App.Pages;

public sealed partial class CapturePage : Page
{
    private CancellationTokenSource? _cts;
    private CaptureSummary? _lastSummary;
    private bool _busy;
    private readonly List<Transition> _liveTransitions = [];
    private bool _liveViewActive;
    private bool _liveSubscribed;
    private int _liveChannelCount;
    private long _liveSampleRate;
    private long _liveSampleCount;

    public CapturePage()
    {
        InitializeComponent();
        PopulateStaticChoices();
        ApplyDefaults();
        App.Host.CaptureSaved += OnCaptureSaved;
        Unloaded += CapturePage_Unloaded;
        _ = LoadLatestAsync();
    }

    private void PopulateStaticChoices()
    {
        OperationCombo.Items.Clear();
        OperationCombo.Items.Add(new ComboBoxItem { Content = "Buffer — bounded capture", Tag = "buffer" });
        OperationCombo.Items.Add(new ComboBoxItem { Content = "Stream — stop after the window", Tag = "stream" });

        SampleRateCombo.Items.Clear();
        foreach (var (label, hz) in new (string, long)[]
                 {
                     ("50 kHz", 50_000),
                     ("100 kHz", 100_000),
                     ("200 kHz", 200_000),
                     ("400 kHz", 400_000),
                     ("500 kHz", 500_000),
                     ("1 MHz", 1_000_000),
                     ("2 MHz", 2_000_000),
                     ("4 MHz", 4_000_000),
                     ("5 MHz", 5_000_000),
                     ("10 MHz", 10_000_000),
                     ("20 MHz", 20_000_000),
                     ("25 MHz", 25_000_000),
                     ("50 MHz", 50_000_000),
                     ("100 MHz", 100_000_000),
                 })
        {
            SampleRateCombo.Items.Add(new ComboBoxItem { Content = label, Tag = hz });
        }

        DurationCombo.Items.Clear();
        foreach (var (label, ms) in new (string, double)[]
                 {
                     ("10 ms", 10),
                     ("50 ms", 50),
                     ("100 ms", 100),
                     ("200 ms", 200),
                     ("500 ms", 500),
                     ("1 s", 1000),
                     ("2 s", 2000),
                     ("5 s", 5000),
                 })
        {
            DurationCombo.Items.Add(new ComboBoxItem { Content = label, Tag = ms });
        }

        ChannelModeCombo.Items.Clear();
        foreach (var channels in new[] { 16, 8, 12, 6, 4, 3 })
        {
            ChannelModeCombo.Items.Add(new ComboBoxItem
            {
                Content = channels == 6 ? "6 channels (default)" : $"{channels} channels",
                Tag = channels,
            });
        }
    }

    private void ApplyDefaults()
    {
        var settings = App.Host.Controller.Settings;
        SelectTag(OperationCombo, settings.DefaultOperationMode);
        SelectTag(ChannelModeCombo, settings.DefaultChannelMode);
        RleCheckBox.IsChecked = settings.DefaultRle;
        SelectTag(SampleRateCombo, settings.DefaultSampleRateHz);
        SelectTag(DurationCombo, settings.DefaultDurationMs);
        _ = RefreshDevicesAsync();
    }

    private async Task RefreshDevicesAsync()
    {
        try
        {
            var devices = await App.Host.Controller.GetDevicesAsync();
            var previous = (DeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            DeviceCombo.Items.Clear();
            DeviceCombo.Items.Add(new ComboBoxItem { Content = "Use current device", Tag = "" });
            foreach (var device in devices.Devices)
            {
                DeviceCombo.Items.Add(new ComboBoxItem { Content = device, Tag = device });
            }

            var match = DeviceCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, previous, StringComparison.OrdinalIgnoreCase));
            DeviceCombo.SelectedItem = match ?? DeviceCombo.Items[0];
        }
        catch
        {
            DeviceCombo.Items.Clear();
            DeviceCombo.Items.Add(new ComboBoxItem { Content = "Use current device", Tag = "" });
            DeviceCombo.SelectedIndex = 0;
        }
    }

    private void UseDefaults_Click(object sender, RoutedEventArgs e) => ApplyDefaults();

    private async void CaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var settings = App.Host.Controller.Settings;
        var device = (DeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var request = new CaptureRequest
        {
            Label = "UI capture",
            Device = string.IsNullOrWhiteSpace(device) ? null : device,
            OperationMode = (OperationCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? settings.DefaultOperationMode,
            SampleRateHz = SelectedLong(SampleRateCombo) ?? settings.DefaultSampleRateHz,
            DurationMs = SelectedDouble(DurationCombo) ?? settings.DefaultDurationMs,
            ChannelMode = SelectedInt(ChannelModeCombo) ?? settings.DefaultChannelMode,
            UseRle = RleCheckBox.IsChecked == true,
            TimeoutMs = 60_000,
        };

        _cts = new CancellationTokenSource();
        if (LiveViewCheckBox.IsChecked == true)
        {
            BeginLiveView(request.ChannelMode ?? settings.DefaultChannelMode, request.SampleRateHz ?? settings.DefaultSampleRateHz);
        }

        SetBusy(true);
        CaptureInfo.IsOpen = false;
        try
        {
            var record = await App.Host.Controller.CaptureAsync(request, _cts.Token);
            await ShowCaptureAsync(record.Summary.Id);
            CaptureInfo.Severity = record.Summary.Warnings.Length > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
            CaptureInfo.Message = record.Summary.Warnings.Length > 0
                ? $"Capture saved as {record.Summary.Id} with {record.Summary.Warnings.Length} warning(s)."
                : $"Capture saved as {record.Summary.Id}.";
            CaptureInfo.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            CaptureInfo.Severity = InfoBarSeverity.Informational;
            CaptureInfo.Message = "Capture cancelled.";
            CaptureInfo.IsOpen = true;
        }
        catch (Exception ex)
        {
            CaptureInfo.Severity = InfoBarSeverity.Error;
            CaptureInfo.Message = ex.Message;
            CaptureInfo.IsOpen = true;
        }
        finally
        {
            SetBusy(false);
            EndLiveView();
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        BusyText.Text = "Cancelling after the current DSView action…";
        _cts?.Cancel();
        App.Host.Controller.CancelCurrent();
    }

    private async void OpenDsView_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await App.Host.ShowDsViewAsync();
        }
        catch (Exception ex)
        {
            CaptureInfo.Severity = InfoBarSeverity.Error;
            CaptureInfo.Message = ex.Message;
            CaptureInfo.IsOpen = true;
        }
    }

    private void BeginLiveView(int channelCount, long sampleRateHz)
    {
        if (!_liveSubscribed)
        {
            App.Host.Controller.LiveCaptureUpdated += OnLiveCaptureUpdated;
            _liveSubscribed = true;
        }

        _liveViewActive = true;
        _liveTransitions.Clear();
        _liveChannelCount = Math.Clamp(channelCount, 1, 16);
        _liveSampleRate = sampleRateHz;
        _liveSampleCount = 0;
        LiveViewCard.Visibility = Visibility.Visible;
        LiveViewStatus.Text = "Waiting for samples…";
        LiveSamplesText.Text = "0";
        LiveDurationText.Text = "0 ms";
        LiveEdgesText.Text = "0";
        LivePreview.SetPreview(
            [new PreviewTransition { TimeSeconds = 0, States = 0 }],
            _liveChannelCount,
            1.0);
    }

    private void EndLiveView()
    {
        _liveViewActive = false;
        LiveViewCard.Visibility = Visibility.Collapsed;
        if (_liveSubscribed)
        {
            App.Host.Controller.LiveCaptureUpdated -= OnLiveCaptureUpdated;
            _liveSubscribed = false;
        }
    }

    private void OnLiveCaptureUpdated(object? sender, NativeCaptureProgress progress)
    {
        if (!_liveViewActive)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_liveViewActive)
            {
                return;
            }

            _liveTransitions.AddRange(progress.NewTransitions);
            _liveSampleCount = progress.SampleCount;
            _liveChannelCount = Math.Clamp(progress.ChannelCount, 1, 16);
            if (progress.SampleRateHz > 0)
            {
                _liveSampleRate = progress.SampleRateHz;
            }

            var duration = _liveSampleRate > 0 ? _liveSampleCount / (double)_liveSampleRate : 0;
            var preview = BuildLivePreview();
            if (preview.Length == 0)
            {
                preview = [new PreviewTransition { TimeSeconds = 0, States = 0 }];
            }

            LivePreview.SetPreview(preview, _liveChannelCount, duration);
            LiveViewStatus.Text = $"Live · {FormatDuration(duration)}";
            LiveSamplesText.Text = _liveSampleCount.ToString("N0");
            LiveDurationText.Text = FormatDuration(duration);
            LiveEdgesText.Text = CountEdges(_liveTransitions).ToString("N0");
        });
    }

    private PreviewTransition[] BuildLivePreview()
    {
        const int maxPoints = 20_000;
        if (_liveTransitions.Count <= maxPoints)
        {
            return _liveTransitions
                .Select(t => new PreviewTransition { TimeSeconds = t.TimeSeconds, States = t.States })
                .ToArray();
        }

        var result = new PreviewTransition[maxPoints];
        var step = (_liveTransitions.Count - 1) / (double)(maxPoints - 1);
        for (var i = 0; i < maxPoints; i++)
        {
            var transition = _liveTransitions[(int)Math.Round(i * step)];
            result[i] = new PreviewTransition { TimeSeconds = transition.TimeSeconds, States = transition.States };
        }

        return result;
    }

    private static long CountEdges(IReadOnlyList<Transition> transitions)
    {
        long edges = 0;
        for (var i = 1; i < transitions.Count; i++)
        {
            edges += System.Numerics.BitOperations.PopCount((uint)(transitions[i - 1].States ^ transitions[i].States));
        }

        return edges;
    }

    private static string FormatDuration(double seconds) =>
        seconds >= 1 ? $"{seconds:0.###} s" : seconds >= 1e-3 ? $"{seconds * 1e3:0.###} ms" : $"{seconds * 1e6:0.###} µs";

    private void SetBusy(bool busy)
    {
        _busy = busy;
        CaptureButton.IsEnabled = !busy;
        DeviceCombo.IsEnabled = !busy;
        OperationCombo.IsEnabled = !busy;
        SampleRateCombo.IsEnabled = !busy;
        DurationCombo.IsEnabled = !busy;
        ChannelModeCombo.IsEnabled = !busy;
        RleCheckBox.IsEnabled = !busy;
        LiveViewCheckBox.IsEnabled = !busy;
        OpenDsViewButton.IsEnabled = !busy;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyRing.IsActive = busy;
        BusyText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (!busy)
        {
            BusyText.Text = "The headless runtime is configuring the analyser and capturing. DSView does not need to be open.";
        }
    }

    private async Task LoadLatestAsync()
    {
        var latest = await Task.Run(() => App.Host.Controller.ListCaptures(1).FirstOrDefault());
        if (latest is not null)
        {
            await ShowCaptureAsync(latest.Id);
        }
    }

    private async Task ShowCaptureAsync(string captureId)
    {
        try
        {
            var detail = await Task.Run(() => App.Host.Controller.GetCapture(captureId, 20_000));
            _lastSummary = detail.Summary;
            ResultEmpty.Visibility = Visibility.Collapsed;
            ResultPanel.Visibility = Visibility.Visible;
            DetailsButton.Visibility = Visibility.Visible;
            ResultTitleText.Text = string.IsNullOrWhiteSpace(detail.Summary.Label) ? detail.Summary.Id : detail.Summary.Label!;
            ResultSubText.Text = $"{detail.Summary.CreatedAt.LocalDateTime:MMM d, HH:mm:ss} | {detail.Summary.Device} | {detail.Summary.OperationMode}{(detail.Summary.Rle ? " | RLE" : "")}";
            ResultRateText.Text = detail.Summary.SampleRateLabel;
            ResultWindowText.Text = detail.Summary.DurationMs >= 1000
                ? $"{detail.Summary.DurationMs / 1000:0.###} s"
                : $"{detail.Summary.DurationMs:0.###} ms";
            ResultChannelsText.Text = detail.Summary.ChannelCount.ToString();
            ResultEdgesText.Text = detail.Summary.EdgeCount.ToString("N0");
            Preview.SetCapture(detail);
            if (detail.Summary.Warnings.Length > 0)
            {
                ResultWarningsText.Text = string.Join("  ", detail.Summary.Warnings);
                ResultWarningsText.Visibility = Visibility.Visible;
            }
            else
            {
                ResultWarningsText.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            CaptureInfo.Severity = InfoBarSeverity.Error;
            CaptureInfo.Message = "Could not load the capture: " + ex.Message;
            CaptureInfo.IsOpen = true;
            DSViewMCP.Engine.DsViewMcpLog.Write("Capture page load failed: " + ex);
        }
    }

    private void OnCaptureSaved(object? sender, CaptureSummary summary)
    {
        if (_busy)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() => _ = ShowCaptureAsync(summary.Id));
    }

    private void CapturePage_Unloaded(object sender, RoutedEventArgs e)
    {
        App.Host.CaptureSaved -= OnCaptureSaved;
        if (_liveSubscribed)
        {
            App.Host.Controller.LiveCaptureUpdated -= OnLiveCaptureUpdated;
            _liveSubscribed = false;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSummary is not null)
        {
            ShellHelper.OpenFolder(_lastSummary.Directory);
        }
    }

    private void AllCaptures_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSummary is not null)
        {
            CapturesPage.PendingSelectionId = _lastSummary.Id;
        }

        App.Window?.NavigateTo("captures");
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSummary is not null)
        {
            CapturesPage.PendingSelectionId = _lastSummary.Id;
        }

        App.Window?.NavigateTo("captures");
    }

    private static void SelectTag(ComboBox combo, object value)
    {
        var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value));
        combo.SelectedItem = item ?? combo.Items.FirstOrDefault();
    }

    private static long? SelectedLong(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag is long value ? value : null;

    private static int? SelectedInt(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag is int value ? value : null;

    private static double? SelectedDouble(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag is double value ? value : null;
}





