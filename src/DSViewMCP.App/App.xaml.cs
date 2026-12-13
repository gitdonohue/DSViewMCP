using DSViewMCP.App.Services;
using Microsoft.UI.Dispatching;
using DSViewMCP.Engine;
using Microsoft.UI.Xaml;

namespace DSViewMCP.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) =>
        {
            DsViewMcpLog.Write("Unhandled WinUI exception: " + args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            DsViewMcpLog.Write("Unhandled AppDomain exception: " + args.ExceptionObject);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            DsViewMcpLog.Write("Unobserved task exception: " + args.Exception);
            args.SetObserved();
        };
    }

    public static App CurrentApp => (App)Current;
    public static AppHost Host { get; private set; } = null!;
    public static MainWindow Window { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        var background = commandLine.Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));

        DsViewMcpLog.Write($"OnLaunched; background={background}; args={string.Join(" ", commandLine)}.");
        if (!SingleInstance.TryAcquire(background))
        {
            DsViewMcpLog.Write("Another instance is already running; exiting this one.");
            Exit();
            return;
        }

        Host = new AppHost(DispatcherQueue.GetForCurrentThread());
        Window = new MainWindow();
        if (background)
        {
            Window.PrepareHidden();
        }
        else
        {
            Window.ShowFromTray();
        }

        SingleInstance.ListenForShowRequest(() =>
        {
            Window.DispatcherQueue.TryEnqueue(() => Window.ShowFromTray());
        });

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            await Host.StartAsync();
        }
        catch (Exception ex)
        {
            Host.AddActivity(new ActivityItem(DateTimeOffset.Now, "error", "Startup: " + ex.Message, null, null, false));
        }

    }

    public async Task ShutdownAsync()
    {
        try
        {
            await Host.DisposeAsync();
        }
        finally
        {
            SingleInstance.Release();
        }
    }
}





