using DSViewMCP.App.Pages;
using DSViewMCP.Engine;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace DSViewMCP.App;

public sealed partial class MainWindow : Window
{
    private bool _exiting;
    private bool _closeBalloonShown;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Title = "DSView MCP";

        try
        {
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        }
        catch
        {
            // The window icon is cosmetic.
        }

        SizeAndCenter();
        AppWindow.Closing += OnClosing;
        App.Host.AttachWindow(this);
        App.Host.StatusChanged += (_, _) => UpdateTitleStatus();
        UpdateTitleStatus();

        NavigationViewControl.SelectedItem = DashboardItem;
        ContentFrame.Navigate(typeof(DashboardPage));
    }

    public bool IsWindowVisible { get; private set; }

    public void PrepareHidden()
    {
        IsWindowVisible = false;
        try
        {
            AppWindow.IsShownInSwitchers = false;
        }
        catch
        {
            // Older Windows App SDK versions may not support this property.
        }
    }

    public void ShowFromTray()
    {
        DsViewMcpLog.Write("Showing main window.");
        AppWindow.Show();
        try
        {
            AppWindow.IsShownInSwitchers = true;
        }
        catch
        {
            // Optional.
        }

        Activate();
        IsWindowVisible = true;
        _ = App.Host.RefreshStatusAsync();
        if (ContentFrame.Content is DashboardPage dashboard)
        {
            dashboard.Refresh();
        }
    }

    public void HideToTray()
    {
        DsViewMcpLog.Write("Hiding main window to tray.");
        IsWindowVisible = false;
        try
        {
            AppWindow.Hide();
            AppWindow.IsShownInSwitchers = false;
        }
        catch
        {
            // Hiding is a convenience; the app can keep running if the window stays visible.
        }

        if (!_closeBalloonShown && App.Host.Settings.ShowTrayNotificationOnClose)
        {
            _closeBalloonShown = true;
            App.Host.Tray?.ShowBalloon("Still running in the tray",
                "DSView MCP keeps the MCP server alive. Right-click the tray icon to capture, open the app, or exit.");
        }
    }

    public void CloseForExit()
    {
        _exiting = true;
        AppWindow.Closing -= OnClosing;
        try
        {
            Close();
        }
        catch
        {
            // The app is exiting anyway.
        }
    }

    public void NavigateTo(string tag)
    {
        foreach (var item in NavigationViewControl.MenuItems.OfType<NavigationViewItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                NavigationViewControl.SelectedItem = item;
                Navigate(tag);
                return;
            }
        }

        foreach (var item in NavigationViewControl.FooterMenuItems.OfType<NavigationViewItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                NavigationViewControl.SelectedItem = item;
                Navigate(tag);
                return;
            }
        }
    }

    private void NavigationView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            Navigate(tag);
        }
    }

    private void Navigate(string tag)
    {
        var pageType = tag switch
        {
            "capture" => typeof(CapturePage),
            "captures" => typeof(CapturesPage),
            "connect" => typeof(ConnectPage),
            "settings" => typeof(SettingsPage),
            "about" => typeof(AboutPage),
            _ => typeof(DashboardPage),
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting)
        {
            return;
        }

        args.Cancel = true;
        if (App.Host.Settings.MinimizeToTrayOnClose)
        {
            HideToTray();
        }
        else
        {
            _ = App.Host.ExitAsync();
        }
    }

    private void UpdateTitleStatus()
    {
        var status = App.Host.LastStatus;
        var running = status?.McpRunning == true;
        TitleStatusDot.Fill = new SolidColorBrush(running
            ? Color.FromArgb(255, 99, 230, 153)
            : Color.FromArgb(255, 255, 99, 99));
        TitleStatusText.Text = running ? "MCP HTTP running" : "MCP HTTP offline";

        if (status?.DsView is { } ds && ds.Installed)
        {
            var device = ds.Device is { Length: > 0 } d ? d : "no device";
            TitleDeviceText.Text = $"Headless  ·  {device}  ·  {ds.SampleRate ?? "—"}";
        }
        else
        {
            TitleDeviceText.Text = status?.DsView?.Installed == false ? "Headless runtime not found" : "Starting headless runtime…";
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private void SizeAndCenter()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int dpi = 96;
            try
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                dpi = (int)GetDpiForWindow(hwnd);
            }
            catch
            {
                // Fall back to 96 DPI.
            }

            var scale = dpi <= 0 ? 1.0 : dpi / 96.0;
            var width = Math.Min((int)(1280 * scale), area.Width - 80);
            var height = Math.Min((int)(830 * scale), area.Height - 80);
            AppWindow.MoveAndResize(new RectInt32(
                area.X + (area.Width - width) / 2,
                area.Y + (area.Height - height) / 2,
                width,
                height));
        }
        catch
        {
            AppWindow.Resize(new SizeInt32(1180, 800));
        }
    }
}



