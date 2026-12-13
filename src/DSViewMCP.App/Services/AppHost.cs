using System.Collections.ObjectModel;
using System.Diagnostics;
using DSViewMCP.Contracts;
using DSViewMCP.Engine;
using DSViewMCP.App.Services.Mcp;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using DSViewMCP.App;
using Windows.UI;

namespace DSViewMCP.App.Services;

public sealed record ActivityItem(DateTimeOffset At, string Kind, string Message, string? Tool, long? DurationMs, bool? Ok)
{
    public string TimeText => At.ToLocalTime().ToString("HH:mm:ss");

    public string Glyph => Kind switch
    {
        "tool" when Ok == false => "\uE783", // error badge
        "tool" => "\uE73E",                 // check
        "client" => "\uE8D4",               // link
        "server" => "\uE968",               // wifi
        _ => "\uE946",                       // info
    };

    public Brush AccentBrush => new SolidColorBrush(Kind switch
    {
        "tool" when Ok == false => Color.FromArgb(255, 255, 99, 99),
        "tool" => Color.FromArgb(255, 99, 230, 153),
        "client" => Color.FromArgb(255, 99, 170, 255),
        "server" => Color.FromArgb(255, 56, 209, 255),
        _ => Color.FromArgb(255, 170, 180, 200),
    });

    public string Detail => Tool is null
        ? ""
        : DurationMs is null ? Tool : $"{Tool}  ·  {DurationMs} ms";
}

public sealed class AppHost : IAsyncDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly McpActivitySink _mcpActivity = new();
    private readonly McpHttpServer _mcpServer;
    private DispatcherQueueTimer? _statusTimer;
    private ServerStatus? _lastStatus;
    private string? _lastTrayTooltip;
    private bool _quickCaptureRunning;
    private bool _disposed;

    public AppHost(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        Controller = new DsViewController();
        _mcpServer = new McpHttpServer(Controller, _mcpActivity);
        _mcpActivity.Reported += OnMcpActivity;
        Controller.CaptureCompleted += OnCaptureCompleted;
        Controller.StateChanged += (_, _) =>
        {
            _dispatcher.TryEnqueue(UpdateTrayTooltip);
            _ = RefreshStatusAsync();
        };
    }

    public DsViewController Controller { get; }
    public ObservableCollection<ActivityItem> Activity { get; } = [];
    public ObservableCollection<CaptureRow> RecentCaptures { get; } = [];
    public string McpUrl => _mcpServer.Url;
    public int McpPort => _mcpServer.Port;
    public string? McpError => _mcpServer.LastError;

    public TrayIcon? Tray { get; private set; }
    public MainWindow? Window { get; private set; }
    public ServerStatus? LastStatus => _lastStatus;
    public DsViewInstallation Installation => Controller.Installation;
    public AppSettings Settings => Controller.Settings;
    public bool ExitRequested { get; private set; }
    public bool QuickCaptureRunning => _quickCaptureRunning;

    public event EventHandler? StatusChanged;
    public event EventHandler? ActivityChanged;
    public event EventHandler<CaptureSummary>? CaptureSaved;

    public async Task StartAsync()
    {
        DsViewMcpLog.Write("AppHost.StartAsync begin.");
        await StartMcpServerAsync();
        AddActivity(new ActivityItem(DateTimeOffset.Now, "server",
            $"DSView MCP started. The MCP HTTP server is listening at {McpUrl}; the window can be closed to the tray.", null, null, true));
        await RefreshStatusAsync();
        StartStatusTimer();
        DsViewMcpLog.Write("AppHost.StartAsync status refresh complete.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await RefreshCapturesAsync(cts.Token);
    }

    private async Task StartMcpServerAsync()
    {
        try
        {
            await _mcpServer.StartAsync(Controller.Settings.McpHttpPort);
            Controller.McpUrl = _mcpServer.Url;
            Controller.McpPort = _mcpServer.Port;
            Controller.McpRunning = true;
            Controller.McpError = null;
        }
        catch (Exception ex)
        {
            Controller.McpUrl = $"http://127.0.0.1:{Controller.Settings.McpHttpPort}/mcp";
            Controller.McpPort = Controller.Settings.McpHttpPort;
            Controller.McpRunning = false;
            Controller.McpError = ex.Message;
            AddActivity(new ActivityItem(DateTimeOffset.Now, "server",
                "MCP HTTP server failed to start: " + ex.Message, null, null, false));
        }
    }

    public void AttachWindow(MainWindow window)
    {
        Window = window;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        Tray = new TrayIcon(hwnd, icon, "DSView MCP — AI logic analyser bridge", () => Controller.IsBusy);
        Tray.OpenRequested += () => _dispatcher.TryEnqueue(ShowWindow);
        Tray.QuickCaptureRequested += () => _ = RunQuickCaptureAsync();
        Tray.ShowDsViewRequested += () => _ = ShowDsViewAsync();
        Tray.OpenCapturesRequested += () => ShellHelper.OpenFolder(Controller.CaptureDirectory);
        Tray.CopyConfigRequested += () =>
        {
            ClipboardHelper.Copy(McpConfig.Generic(McpUrl));
            Tray.ShowBalloon("MCP config copied", "Paste it into your AI client's MCP configuration.");
        };
        Tray.ExitRequested += () => _ = ExitAsync();
        _lastTrayTooltip = null;
        UpdateTrayTooltip();
    }

    public void ShowWindow()
    {
        Window?.ShowFromTray();
    }

    public void HideWindow()
    {
        Window?.HideToTray();
    }

    public async Task ExitAsync()
    {
        if (ExitRequested)
        {
            return;
        }

        ExitRequested = true;
        Tray?.Dispose();
        Tray = null;
        try
        {
            await _mcpServer.StopAsync();
        }
        catch
        {
            // Best effort shutdown.
        }

        Controller.McpRunning = false;
        Controller.Dispose();
        Window?.CloseForExit();
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    public async Task RefreshStatusAsync()
    {
        try
        {
            var status = await Controller.BuildServerStatusAsync();
            _lastStatus = status;
            _dispatcher.TryEnqueue(() =>
            {
                StatusChanged?.Invoke(this, EventArgs.Empty);
                UpdateTrayTooltip();
            });
        }
        catch
        {
            // A transient DSView window state should not break the UI.
        }
    }

    public async Task RefreshCapturesAsync(CancellationToken cancellationToken = default)
    {
        var captures = await Task.Run(() => Controller.ListCaptures(8), cancellationToken);
        _dispatcher.TryEnqueue(() =>
        {
            RecentCaptures.Clear();
            foreach (var capture in captures)
            {
                RecentCaptures.Add(new CaptureRow(capture));
            }
        });
    }

    public async Task RunQuickCaptureAsync()
    {
        if (_quickCaptureRunning || Controller.IsBusy)
        {
            return;
        }

        _quickCaptureRunning = true;
        UpdateTrayTooltip();
        AddActivity(new ActivityItem(DateTimeOffset.Now, "tool", "Tray quick capture started.", "capture", null, null));
        try
        {
            var settings = Controller.Settings;
            var record = await Controller.CaptureAsync(new CaptureRequest
            {
                Label = "Tray quick capture",
                OperationMode = settings.DefaultOperationMode,
                SampleRateHz = settings.DefaultSampleRateHz,
                DurationMs = settings.DefaultDurationMs,
                ChannelMode = settings.DefaultChannelMode,
                TimeoutMs = 60_000,
            });

            Tray?.ShowBalloon("Capture saved", $"{record.Summary.DurationMs:0.#} ms at {record.Summary.SampleRateLabel}, {record.Summary.EdgeCount} edges.");
            await RefreshCapturesAsync();
        }
        catch (Exception ex)
        {
            Tray?.ShowBalloon("Capture failed", ex.Message);
            AddActivity(new ActivityItem(DateTimeOffset.Now, "tool", "Quick capture: " + ex.Message, "capture", null, false));
        }
        finally
        {
            _quickCaptureRunning = false;
            UpdateTrayTooltip();
        }
    }

    public async Task ShowDsViewAsync()
    {
        try
        {
            await Controller.ShowDsViewAsync();
        }
        catch (Exception ex)
        {
            Tray?.ShowBalloon("Could not show DSView", ex.Message);
        }
    }

    public void AddActivity(ActivityItem item)
    {
        _dispatcher.TryEnqueue(() =>
        {
            Activity.Insert(0, item);
            while (Activity.Count > 200)
            {
                Activity.RemoveAt(Activity.Count - 1);
            }

            ActivityChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void OnMcpActivity(object? sender, McpToolActivity activity)
    {
        AddActivity(new ActivityItem(
            activity.At,
            "tool",
            activity.Ok ? $"MCP tool {activity.Tool}." : $"MCP tool {activity.Tool} failed: {activity.Error}",
            activity.Tool,
            activity.DurationMs,
            activity.Ok));
    }

    private void OnCaptureCompleted(object? sender, CaptureSummary summary)
    {
        AddActivity(new ActivityItem(
            DateTimeOffset.Now,
            "tool",
            $"Capture saved: {summary.Id}",
            "capture",
            null,
            true));
        _ = RefreshCapturesAsync();
        _dispatcher.TryEnqueue(UpdateTrayTooltip);
        CaptureSaved?.Invoke(this, summary);
        if (Window?.IsWindowVisible == false)
        {
            Tray?.ShowBalloon("Capture saved", $"{summary.DurationMs:0.#} ms at {summary.SampleRateLabel}.");
        }
    }

    private void StartStatusTimer()
    {
        _statusTimer = _dispatcher.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(4);
        _statusTimer.Tick += (_, _) => _ = RefreshStatusAsync();
        _statusTimer.Start();
    }

    private void UpdateTrayTooltip()
    {
        if (Tray is null)
        {
            return;
        }

        var mcpReady = Controller.McpRunning;
        var busy = Controller.IsBusy || _quickCaptureRunning;
        var status = !mcpReady
            ? "MCP offline"
            : busy
                ? "MCP ready, capturing"
                : "MCP ready, idle";

        if (mcpReady)
        {
            var ds = _lastStatus?.DsView;
            if (ds?.EngineReady == false)
            {
                status += ", engine unavailable";
            }
            else if (ds?.Device is { Length: > 0 } device)
            {
                status += ", " + device;
            }
            else
            {
                status += ", no device";
            }
        }

        var tooltip = $"DSView MCP | {McpUrl} | {status}";
        if (string.Equals(tooltip, _lastTrayTooltip, StringComparison.Ordinal))
        {
            return;
        }

        _lastTrayTooltip = tooltip;
        Tray.SetTooltip(tooltip);
        DsViewMcpLog.Write("Tray tooltip: " + tooltip);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _statusTimer?.Stop();
        Tray?.Dispose();
        Tray = null;
        _mcpActivity.Reported -= OnMcpActivity;
        await _mcpServer.DisposeAsync();
        Controller.Dispose();
    }
}






