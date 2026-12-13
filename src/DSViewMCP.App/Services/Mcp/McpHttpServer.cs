using System.Net;
using DSViewMCP.Engine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DSViewMCP.App.Services.Mcp;

/// <summary>
/// Hosts the MCP Streamable HTTP endpoint inside the tray app. The endpoint is bound to
/// loopback only, so the analyser is never exposed to the network.
/// </summary>
public sealed class McpHttpServer : IAsyncDisposable
{
    public const int DefaultPort = AppSettings.DefaultMcpHttpPort;
    private readonly DsViewController _controller;
    private readonly McpActivitySink _activity;
    private WebApplication? _app;

    public McpHttpServer(DsViewController controller, McpActivitySink activity)
    {
        _controller = controller;
        _activity = activity;
    }

    public int Port { get; private set; } = DefaultPort;
    public string Url => $"http://127.0.0.1:{Port}/mcp";
    public bool Running { get; private set; }
    public string? LastError { get; private set; }

    public async Task StartAsync(int port, CancellationToken cancellationToken = default)
    {
        if (Running)
        {
            return;
        }

        Port = port is > 0 and <= 65535 ? port : DefaultPort;
        LastError = null;
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ApplicationName = "DSViewMCP",
                ContentRootPath = AppContext.BaseDirectory,
                Args = [],
            });

            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1;[::1]";

            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.ListenLocalhost(Port);
            });

            builder.Services.AddSingleton(_controller);
            builder.Services.AddSingleton(_activity);
            builder.Services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "dsview",
                    Version = typeof(McpHttpServer).Assembly.GetName().Version?.ToString(3) ?? "0.3.0",
                };
                options.ServerInstructions =
                    "DSView MCP captures headlessly from a DreamSourceLab logic analyser through DSView's libsigrok4DSL runtime; " +
                    "the DSView window does not need to be open. Start with status and list_devices. Configure the device, run capture, " +
                    "then analyze_capture or decode_uart/decode_spi/decode_i2c using the returned captureId. Captures are kept on disk so " +
                    "later calls can decode them again with different settings. Only one program can hold the analyser, so close DSView " +
                    "before capturing. If no hardware is connected, 'Demo Device' exercises the workflow with a fixed stimulus but has no real bus traffic.";
            })
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<DsViewMcpTools>();

            var app = builder.Build();
            app.MapGet("/", () => Results.Json(new
            {
                name = "DSView MCP",
                transport = "streamable-http",
                mcp = "/mcp",
                status = "ok",
            }));
            app.MapMcp("/mcp");

            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            _app = app;
            Running = true;
            DsViewMcpLog.Write($"MCP HTTP server listening at {Url}.");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Running = false;
            DsViewMcpLog.Write($"MCP HTTP server failed to start on port {Port}: {ex}");
            throw;
        }
    }

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;
        Running = false;
        if (app is null)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best effort shutdown.
        }

        try
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Best effort disposal.
        }

        DsViewMcpLog.Write("MCP HTTP server stopped.");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}


