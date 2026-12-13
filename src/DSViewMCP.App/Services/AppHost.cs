using System.Collections.ObjectModel;
using System.Diagnostics;
using DSViewMCP.Contracts;
using DSViewMCP.Engine;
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
    private DispatcherQueueTimer? _statusTimer;
    private ServerStatus? _lastStatus;
    private bool _quickCaptureRunning;
    private bool _disposed;

    public AppHost(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        Controller = new DsViewController();
        BridgePath = FindBridgePath() ?? "";
        ApiServer = new NamedPipeApiServer(Controller.Settings.PipeName, Controller);
        ApiServer.Activity += OnApiActivity;
        Controller.CaptureCompleted += OnCaptureCompleted;
        Controller.StateChanged += (_, _) => _ = RefreshStatusAsync();
    }

    public DsViewController Controller { get; }
    public NamedPipeApiServer ApiServer { get; }
    public ObservableCollection<ActivityItem> Activity { get; } = [];
    public ObservableCollection<CaptureRow> RecentCaptures { get; } = [];
    public string BridgePath { get; }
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
        ApiServer.Start();
        AddActivity(new ActivityItem(DateTimeOffset.Now, "server", "DSView MCP started. The MCP server is listening and the window can be closed to the tray.", null, null, true));
        await RefreshStatusAsync();
        StartStatusTimer();
        DsViewMcpLog.Write("AppHost.StartAsync status refresh complete.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await RefreshCapturesAsync(cts.Token);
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
            ClipboardHelper.Copy(McpConfig.Generic(BridgePath));
            Tray.ShowBalloon("MCP config copied", "Paste it into your AI client's MCP configuration.");
        };
        Tray.ExitRequested += () => _ = ExitAsync();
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
            await ApiServer.DisposeAsync();
        }
        catch
        {
            // Best effort shutdown.
        }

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
        Tray?.SetTooltip("DSView MCP — capturing…");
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

    private void OnApiActivity(object? sender, ApiActivity activity)
    {
        AddActivity(new ActivityItem(activity.At, activity.Kind, activity.Message, activity.Tool, activity.DurationMs, activity.Ok));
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

        var ds = _lastStatus?.DsView;
        var device = ds?.Device is { Length: > 0 } d ? d : "no device";
        Tray.SetTooltip(Controller.IsBusy
            ? "DSView MCP — working…"
            : $"DSView MCP — {device} · {(_lastStatus?.ActiveClients ?? 0)} client(s)");
    }

    private static string? FindBridgePath()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "DsViewMCP.Bridge.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "DsViewMCP.Bridge", "DsViewMCP.Bridge.exe"),
        };

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            var bridgeProject = Path.Combine(current.FullName, "src", "DSViewMCP.Bridge");
            if (Directory.Exists(bridgeProject))
            {
                try
                {
                    candidates.AddRange(Directory.EnumerateFiles(bridgeProject, "DsViewMCP.Bridge.exe", SearchOption.AllDirectories));
                }
                catch
                {
                    // Ignore enumeration issues in development layouts.
                }
            }
        }

        return candidates
            .Select(c =>
            {
                try
                {
                    return Path.GetFullPath(c);
                }
                catch
                {
                    return c;
                }
            })
            .FirstOrDefault(File.Exists);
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
        await ApiServer.DisposeAsync();
        Controller.Dispose();
    }
}





