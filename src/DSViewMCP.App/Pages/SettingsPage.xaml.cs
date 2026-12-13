using DSViewMCP.App.Services;
using DSViewMCP.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DSViewMCP.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        PopulateChoices();
        Reload();
        VersionText.Text = $"DSView MCP {typeof(App).Assembly.GetName().Version?.ToString(3)}";
    }

    private void PopulateChoices()
    {
        DefaultRateCombo.Items.Clear();
        foreach (var (label, hz) in new (string, long)[]
                 {
                     ("50 kHz", 50_000), ("100 kHz", 100_000), ("200 kHz", 200_000), ("400 kHz", 400_000),
                     ("500 kHz", 500_000), ("1 MHz", 1_000_000), ("2 MHz", 2_000_000), ("4 MHz", 4_000_000),
                     ("5 MHz", 5_000_000), ("10 MHz", 10_000_000), ("20 MHz", 20_000_000), ("25 MHz", 25_000_000),
                     ("50 MHz", 50_000_000), ("100 MHz", 100_000_000),
                 })
        {
            DefaultRateCombo.Items.Add(new ComboBoxItem { Content = label, Tag = hz });
        }

        DefaultChannelCombo.Items.Clear();
        foreach (var channels in new[] { 16, 12, 8, 6, 4, 3 })
        {
            DefaultChannelCombo.Items.Add(new ComboBoxItem { Content = $"{channels} channels", Tag = channels });
        }
    }

    private void Reload()
    {
        var settings = App.Host.Controller.Settings;
        DsViewPathBox.Text = settings.DsViewPath ?? App.Host.Controller.Installation.ExecutablePath ?? "";
        CaptureFolderBox.Text = settings.CaptureDirectory;
        Select(DefaultOperationCombo, settings.DefaultOperationMode);
        Select(DefaultRateCombo, settings.DefaultSampleRateHz);
        DefaultDurationBox.Value = settings.DefaultDurationMs;
        Select(DefaultChannelCombo, settings.DefaultChannelMode);
        RleToggle.IsOn = settings.DefaultRle;
        MinimizeToggle.IsOn = settings.MinimizeToTrayOnClose;
        NotificationToggle.IsOn = settings.ShowTrayNotificationOnClose;
        StartupToggle.IsOn = settings.StartWithWindows;
        SettingsPathText.Text = AppPaths.SettingsFile;
        McpPortBox.Value = settings.McpHttpPort;
        McpEndpointText.Text = App.Host.McpUrl;
        NativeRuntimeText.Text = FormatRuntimeText();
        NativeRuntimeBox.Text = settings.NativeRuntimeDirectory ?? "";
        UpdateFoundText();
    }

    private string FormatRuntimeText()
    {
        var runtime = App.Host.Controller.Runtime;
        return runtime.Directory is { Length: > 0 } directory
            ? $"{directory}  ({(runtime.Found ? "runtime found" : "runtime missing")})"
            : "not found (third_party\\dsview-native or DsViewNative)";
    }

    private void UpdateFoundText()
    {
        var path = DsViewPathBox.Text?.Trim();
        var install = DsViewLocator.Find(string.IsNullOrWhiteSpace(path) ? null : path);
        DsViewFoundText.Text = install.IsInstalled
            ? $"Found: {install.ExecutablePath}"
            : "DSView was not found at that path. Leave it blank to auto-detect under Program Files.";
        DsViewFoundText.Foreground = install.IsInstalled
            ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 99, 99));
    }

    private async void BrowseDsView_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            DsViewPathBox.Text = file.Path;
            UpdateFoundText();
        }
    }

    private async void BrowseCaptureFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            CaptureFolderBox.Text = folder.Path;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = App.Host.Controller.Settings;
        var dsViewPath = DsViewPathBox.Text?.Trim();
        var nativeRuntime = NativeRuntimeBox.Text?.Trim();
        var captureFolder = CaptureFolderBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(captureFolder))
        {
            ShowInfo(InfoBarSeverity.Error, "Choose a capture library folder.");
            return;
        }

        try
        {
            Directory.CreateDirectory(captureFolder);
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "The capture folder cannot be created: " + ex.Message);
            return;
        }

        var updated = new AppSettings
        {
            DsViewPath = string.IsNullOrWhiteSpace(dsViewPath) ? null : dsViewPath,
            NativeRuntimeDirectory = string.IsNullOrWhiteSpace(nativeRuntime) ? null : nativeRuntime,
            CaptureDirectory = captureFolder,
            DefaultOperationMode = (DefaultOperationCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "buffer",
            DefaultSampleRateHz = (DefaultRateCombo.SelectedItem as ComboBoxItem)?.Tag is long hz ? hz : 50_000_000,
            DefaultDurationMs = double.IsNaN(DefaultDurationBox.Value) ? 1000 : DefaultDurationBox.Value,
            DefaultChannelMode = (DefaultChannelCombo.SelectedItem as ComboBoxItem)?.Tag is int ch ? ch : 6,
            DefaultRle = RleToggle.IsOn,
            MinimizeToTrayOnClose = MinimizeToggle.IsOn,
            ShowTrayNotificationOnClose = NotificationToggle.IsOn,
            StartWithWindows = StartupToggle.IsOn,
            McpHttpPort = (int)Math.Clamp(double.IsNaN(McpPortBox.Value) ? settings.McpHttpPort : McpPortBox.Value, 1024, 65535),
            PreferCompressedExport = settings.PreferCompressedExport,
        };

        try
        {
            App.Host.Controller.SaveSettings(updated);
            await App.Host.RefreshStatusAsync();
            var requestedRuntime = string.IsNullOrWhiteSpace(updated.NativeRuntimeDirectory)
                ? null
                : NativeRuntimeLocator.Find(updated.NativeRuntimeDirectory);
            var runtimeChanged = requestedRuntime is not null &&
                !string.Equals(App.Host.Controller.Runtime.Directory, requestedRuntime.Directory, StringComparison.OrdinalIgnoreCase);
            if (updated.McpHttpPort != App.Host.McpPort)
            {
                ShowInfo(InfoBarSeverity.Success, "Settings saved. Restart DSView MCP to serve MCP on the new HTTP port; the current URL stays available until then.");
            }
            else
            {
                ShowInfo(InfoBarSeverity.Success, runtimeChanged
                    ? requestedRuntime!.Found
                        ? "Settings saved. Restart DSView MCP to load the selected headless runtime."
                        : "Settings saved, but that runtime folder has no libsigrok4dsl.dll. The current runtime is still in use."
                    : "Settings saved. The next capture and quick capture will use them.");
            }
            NativeRuntimeText.Text = FormatRuntimeText();
            UpdateFoundText();
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Could not save settings: " + ex.Message);
        }
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        SettingsInfo.IsOpen = false;
        Reload();
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.BaseDirectory);
        ShellHelper.OpenFolder(AppPaths.BaseDirectory);
    }

    private async void BrowseNativeRuntime_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            NativeRuntimeBox.Text = folder.Path;
        }
    }

    private void OpenNativeRuntime_Click(object sender, RoutedEventArgs e)
    {
        var typed = NativeRuntimeBox.Text?.Trim();
        var directory = !string.IsNullOrWhiteSpace(typed) && Directory.Exists(typed)
            ? typed
            : App.Host.Controller.Runtime.Directory;
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            ShellHelper.OpenFolder(directory);
            return;
        }

        ShowInfo(InfoBarSeverity.Error, "The headless runtime folder was not found. Build or publish with third_party\\dsview-native included.");
    }

    private void OpenCaptures_Click(object sender, RoutedEventArgs e) =>
        ShellHelper.OpenFolder(App.Host.Controller.CaptureDirectory);

    private void ShowInfo(InfoBarSeverity severity, string message)
    {
        SettingsInfo.Severity = severity;
        SettingsInfo.Message = message;
        SettingsInfo.IsOpen = true;
    }

    private static void Select(ComboBox combo, object value)
    {
        var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value));
        combo.SelectedItem = item ?? combo.Items.FirstOrDefault();
    }
}





