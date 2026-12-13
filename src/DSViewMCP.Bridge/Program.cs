using DSViewMCP.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

var builder = Host.CreateApplicationBuilder(args);

// stdout is the MCP wire. Every diagnostic must go to stderr.
builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton<ApiClient>();
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation
        {
            Name = "dsview",
            Version = typeof(ApiClient).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
        };
        options.ServerInstructions =
            "DSView MCP captures headlessly from a DreamSourceLab logic analyser through DSView's libsigrok4DSL runtime; " +
            "the DSView window does not need to be open. Start with status and list_devices. Configure the device, run capture, " +
            "then analyze_capture or decode_uart/decode_spi/decode_i2c using the returned captureId. Captures are kept on disk so " +
            "later calls can decode them again with different settings. Only one program can hold the analyser, so close DSView " +
            "before capturing. If no hardware is connected, 'Demo Device' exercises the workflow with a fixed stimulus but has no real bus traffic.";
    })
    .WithStdioServerTransport()
    .WithTools<DsViewTools>();

await builder.Build().RunAsync();

