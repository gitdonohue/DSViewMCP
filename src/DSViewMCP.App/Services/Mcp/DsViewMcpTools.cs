using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using DSViewMCP.Contracts;
using DSViewMCP.Engine;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace DSViewMCP.App.Services.Mcp;

/// <summary>
/// MCP tools served directly by the tray app over Streamable HTTP. They call the same
/// controller as the WinUI pages, so there is no bridge process and no IPC hop.
/// </summary>
[McpServerToolType]
public sealed class DsViewMcpTools
{
    private readonly DsViewController _controller;
    private readonly McpActivitySink _activity;

    public DsViewMcpTools(DsViewController controller, McpActivitySink activity)
    {
        _controller = controller;
        _activity = activity;
    }

    [McpServerTool(Name = "status", ReadOnly = true, Title = "DSView MCP status")]
    [Description("Check the DSView MCP app, the HTTP endpoint, the headless libsigrok4DSL runtime, the connected logic analyser, the current sample rate and window, and any warnings. Call this first when a capture or decode fails.")]
    public Task<string> Status(CancellationToken cancellationToken) =>
        RunAsync("status", () => _controller.BuildServerStatusAsync(cancellationToken), cancellationToken);

    [McpServerTool(Name = "list_devices", ReadOnly = true, Title = "List logic analysers")]
    [Description("List the devices the headless libsigrok4DSL runtime can select and the DreamSourceLab instruments currently connected over USB. Use 'Demo Device' to exercise the pipeline without hardware.")]
    public Task<string> ListDevices(CancellationToken cancellationToken) =>
        RunAsync("list_devices", () => _controller.GetDevicesAsync(cancellationToken), cancellationToken);

    [McpServerTool(Name = "get_configuration", ReadOnly = true, Title = "Get DSView configuration")]
    [Description("Read the current headless capture configuration: device, sampling rate, capture window and operation mode.")]
    public Task<string> GetConfiguration(CancellationToken cancellationToken) =>
        RunAsync("get_configuration", () => _controller.GetConfigurationAsync(cancellationToken), cancellationToken);

    [McpServerTool(Name = "configure", Title = "Configure the logic analyser")]
    [Description("Configure the headless capture settings used by the next capture. operationMode is 'buffer' (analyser memory, bounded by durationMs) or 'stream' (samples streamed to the PC). channelMode is the number of enabled channels (1-16); fewer channels allow higher sample rates. Capture is headless: the DSView window never needs to open. RLE compression is enabled by default for buffer captures; set rle=false to disable it.")]
    public Task<string> Configure(
        [Description("Device name from list_devices, for example 'DSLogic Plus' or 'Demo Device'. Leave null to keep the current device.")] string? device = null,
        [Description("'buffer' for a bounded capture, or 'stream' for continuous capture until stop. Defaults to the app setting.")] string? operationMode = null,
        [Description("Requested sample rate in Hz, for example 1000000 or 50000000. The nearest rate supported by the selected channel mode is used.")] long? sampleRateHz = null,
        [Description("Capture window in milliseconds, for example 1000. In buffer mode the analyser stops after this window; in stream mode a matching sample limit stops the transfer.")] double? durationMs = null,
        [Description("Number of enabled channels (1-16). The runtime picks a device channel group that can hold them; fewer channels allow higher sample rates.")] int? channelMode = null,
        [Description("Use hardware RLE compression for buffer captures. This can store a longer window in analyser memory; the data is decompressed transparently. Defaults to the app setting (enabled). Ignored for stream mode or unsupported devices.")] bool? rle = null,
        CancellationToken cancellationToken = default) =>
        RunAsync("configure", () => _controller.ConfigureAsync(new ConfigureRequest
        {
            Device = device,
            OperationMode = operationMode,
            SampleRateHz = sampleRateHz,
            DurationMs = durationMs,
            ChannelMode = channelMode,
            Rle = rle,
        }, cancellationToken), cancellationToken);

    [McpServerTool(Name = "capture", Title = "Capture logic analyser data")]
    [Description("Run a headless capture through DSView's libsigrok4DSL runtime and import it. Returns a captureId plus channel edge counts, estimated frequencies, duty cycles and timing metadata. Use buffer mode with durationMs for a reliable bounded capture. Typical example: sampleRateHz=1000000, durationMs=1000, channelMode=8. DSView does not need to be open; only one program can hold the analyser. Hardware RLE compression is enabled by default; set useRle=false to disable it.")]
    public async Task<string> Capture(
        [Description("Short human-readable label stored with the capture.")] string? label = null,
        [Description("Optional notes about the signal or test, stored with the capture.")] string? notes = null,
        [Description("Device name from list_devices. Leave null to keep the current device.")] string? device = null,
        [Description("'buffer' or 'stream'. Defaults to the app setting (usually buffer).")] string? operationMode = null,
        [Description("Requested sample rate in Hz. Defaults to the app setting (50 MHz).")] long? sampleRateHz = null,
        [Description("Capture window in milliseconds for buffer mode, or stream duration for stream mode. Defaults to the app setting (1 s).")] double? durationMs = null,
        [Description("Number of enabled channels (1-16). The runtime picks a device channel group that can hold them. Defaults to the app setting (6).")] int? channelMode = null,
        [Description("Use hardware RLE compression for buffer captures, allowing a longer window in analyser memory. Omit to use the app setting (enabled by default); it is ignored in stream mode or when unsupported.")] bool? useRle = null,
        [Description("Maximum time to wait for the capture, in milliseconds.")] int timeoutMs = 60000,
        CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var record = await _controller.CaptureAsync(new CaptureRequest
            {
                Label = label,
                Notes = notes,
                Device = device,
                OperationMode = operationMode,
                SampleRateHz = sampleRateHz,
                DurationMs = durationMs,
                ChannelMode = channelMode,
                UseRle = useRle,
                TimeoutMs = timeoutMs,
            }, cancellationToken).ConfigureAwait(false);
            Report("capture", started, true);
            return Json(record.Summary);
        }
        catch (Exception ex)
        {
            Report("capture", started, false, ex.Message);
            throw ToMcpException(ex);
        }
    }

    [McpServerTool(Name = "list_captures", ReadOnly = true, Title = "List saved captures")]
    [Description("List captures previously imported by DSView MCP, newest first, with their ids and summary metrics.")]
    public Task<string> ListCaptures(
        [Description("Maximum number of captures to return (1-500).")] int limit = 20,
        CancellationToken cancellationToken = default) =>
        RunAsync("list_captures", () => _controller.GetCaptureList(Math.Clamp(limit, 1, 500)), cancellationToken);

    [McpServerTool(Name = "get_capture", ReadOnly = true, Title = "Get a capture")]
    [Description("Get one capture's metadata, per-channel edge counts, estimated frequency/duty cycle and a compact preview of its transitions. Use a small previewPoints value for a quick look.")]
    public Task<string> GetCapture(
        [Description("Capture id returned by capture or list_captures.")] string captureId,
        [Description("Maximum number of preview transitions (10-20000).")] int previewPoints = 200,
        CancellationToken cancellationToken = default) =>
        RunAsync("get_capture", () => _controller.GetCapture(captureId, previewPoints), cancellationToken);

    [McpServerTool(Name = "analyze_capture", ReadOnly = true, Title = "Measure signal timing")]
    [Description("Measure edges, frequency, period, duty cycle and pulse widths for selected channels inside an optional time window. This is useful for checking a clock, PWM output, reset pulse or bus idle time.")]
    public Task<string> AnalyzeCapture(
        [Description("Capture id.")] string captureId,
        [Description("Zero-based channel indices to analyze. Omit to analyze all channels.")] int[]? channels = null,
        [Description("Start of the analysis window in seconds. Omit for the beginning of the capture.")] double? startSeconds = null,
        [Description("End of the analysis window in seconds. Omit for the end of the capture.")] double? endSeconds = null,
        [Description("Include up to this many pulse start/duration pairs per channel. Omit for metrics only.")] int? maxPulses = null,
        CancellationToken cancellationToken = default) =>
        RunAsync("analyze_capture", () => Task.Run(() => _controller.Analyze(new AnalyzeRequest
        {
            CaptureId = captureId,
            Channels = channels,
            StartSeconds = startSeconds,
            EndSeconds = endSeconds,
            MaxPulses = maxPulses,
        }), cancellationToken), cancellationToken);

    [McpServerTool(Name = "export_capture", Title = "Export a capture file")]
    [Description("Export a stored capture as VCD (for GTKWave/Sigrok/PulseView), normalized CSV, JSON, a DSView .dsl file, an SVG waveform, or a PNG rendered from that SVG. When format is 'png', the SVG is written alongside the PNG. By default files are written into the capture's folder.")]
    public Task<string> ExportCapture(
        [Description("Capture id.")] string captureId,
        [Description("Format: 'vcd', 'csv', 'json', 'dsl', 'svg' or 'png'.")] string format = "vcd",
        [Description("Optional absolute output path. The capture folder is used when omitted.")] string? outputPath = null,
        [Description("Optional channel indices to export. Omit for all channels.")] int[]? channels = null,
        [Description("Image width in pixels for svg/png output (640-8192). Defaults to 1600.")] int? imageWidth = null,
        CancellationToken cancellationToken = default) =>
        RunAsync("export_capture", () => Task.Run(() => _controller.Export(new ExportRequest
        {
            CaptureId = captureId,
            Format = format,
            OutputPath = outputPath,
            Channels = channels,
            ImageWidth = imageWidth,
        }), cancellationToken), cancellationToken);

    [McpServerTool(Name = "list_decoders", ReadOnly = true, Title = "List protocol decoders")]
    [Description("List the built-in decoders (UART, SPI, I2C) and the protocol decoder catalogue bundled with the installed DSView. Use the built-in decoders on a capture id with decode_uart, decode_spi or decode_i2c.")]
    public Task<string> ListDecoders(CancellationToken cancellationToken) =>
        RunAsync("list_decoders", () => _controller.GetDecoders(), cancellationToken);

    [McpServerTool(Name = "decode_uart", ReadOnly = true, Title = "Decode UART")]
    [Description("Decode an asynchronous UART stream from a captured channel. The capture must have a sample rate. UART sends the least-significant data bit first; the result includes value, hex, character and parity/framing errors.")]
    public Task<string> DecodeUart(
        [Description("Capture id.")] string captureId,
        [Description("Channel carrying the UART line.")] int rxChannel,
        [Description("Baud rate, for example 9600 or 115200.")] long baudRate = 115200,
        [Description("Data bits (5-9).")] int dataBits = 8,
        [Description("Parity: none, even, odd, mark or space.")] string parity = "none",
        [Description("Stop bits: 1, 1.5 or 2.")] double stopBits = 1,
        [Description("Set true if the line is inverted (idle low).")] bool inverted = false,
        [Description("Maximum frames to return.")] int maxFrames = 256,
        CancellationToken cancellationToken = default) =>
        RunAsync("decode_uart", () => Task.Run(() => _controller.DecodeUart(new UartDecodeRequest
        {
            CaptureId = captureId,
            RxChannel = rxChannel,
            BaudRate = baudRate,
            DataBits = dataBits,
            Parity = parity,
            StopBits = stopBits,
            Inverted = inverted,
            MaxFrames = maxFrames,
        }), cancellationToken), cancellationToken);

    [McpServerTool(Name = "decode_spi", ReadOnly = true, Title = "Decode SPI")]
    [Description("Decode SPI words from a capture. Supply the clock and at least one of MOSI/MISO; CS is optional. CPOL/CPHA select the sampling edge, and bitOrder is 'msb' or 'lsb'.")]
    public Task<string> DecodeSpi(
        [Description("Capture id.")] string captureId,
        [Description("SPI clock channel.")] int clockChannel,
        [Description("MOSI data channel (master to slave).")] int? mosiChannel = null,
        [Description("MISO data channel (slave to master).")] int? misoChannel = null,
        [Description("Optional chip-select channel.")] int? csChannel = null,
        [Description("Clock polarity (0 or 1).")] bool cpol = false,
        [Description("Clock phase (0 or 1).")] bool cpha = false,
        [Description("Bits per word (1-32).")] int bitsPerWord = 8,
        [Description("Bit order: 'msb' or 'lsb'.")] string bitOrder = "msb",
        [Description("Set false if chip select is active high.")] bool csActiveLow = true,
        [Description("Maximum words to return.")] int maxWords = 512,
        CancellationToken cancellationToken = default) =>
        RunAsync("decode_spi", () => Task.Run(() => _controller.DecodeSpi(new SpiDecodeRequest
        {
            CaptureId = captureId,
            ClockChannel = clockChannel,
            MosiChannel = mosiChannel,
            MisoChannel = misoChannel,
            CsChannel = csChannel,
            Cpol = cpol,
            Cpha = cpha,
            BitsPerWord = bitsPerWord,
            BitOrder = bitOrder,
            CsActiveLow = csActiveLow,
            MaxWords = maxWords,
        }), cancellationToken), cancellationToken);

    [McpServerTool(Name = "decode_i2c", ReadOnly = true, Title = "Decode I2C")]
    [Description("Decode I2C transfers from SCL and SDA channels. The result includes start/stop timing, 7-bit address, read/write direction, data bytes and ACK/NACK state.")]
    public Task<string> DecodeI2c(
        [Description("Capture id.")] string captureId,
        [Description("I2C SCL channel.")] int sclChannel,
        [Description("I2C SDA channel.")] int sdaChannel,
        [Description("Maximum transfers to return.")] int maxTransfers = 256,
        CancellationToken cancellationToken = default) =>
        RunAsync("decode_i2c", () => Task.Run(() => _controller.DecodeI2c(new I2cDecodeRequest
        {
            CaptureId = captureId,
            SclChannel = sclChannel,
            SdaChannel = sdaChannel,
            MaxTransfers = maxTransfers,
        }), cancellationToken), cancellationToken);

    [McpServerTool(Name = "open_dsview", Title = "Show the DSView window")]
    [Description("Launch the optional DSView viewer for visual inspection. Capture itself is headless and does not need the DSView window.")]
    public async Task<string> OpenDsView(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await _controller.ShowDsViewAsync(cancellationToken).ConfigureAwait(false);
            Report("open_dsview", started, true);
            return Json(new { launched = true, message = "The optional DSView viewer was launched." });
        }
        catch (Exception ex)
        {
            Report("open_dsview", started, false, ex.Message);
            throw ToMcpException(ex);
        }
    }

    [McpServerTool(Name = "delete_capture", Destructive = true, Title = "Delete a capture")]
    [Description("Permanently delete a stored capture and its files. Ask the user before deleting a capture they may still need.")]
    public Task<string> DeleteCapture(
        [Description("Capture id to delete.")] string captureId,
        CancellationToken cancellationToken = default) =>
        RunAsync("delete_capture", () =>
        {
            _controller.DeleteCapture(captureId);
            return new { deleted = captureId };
        }, cancellationToken);

    private async Task<string> RunAsync<T>(string tool, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await action().ConfigureAwait(false);
            Report(tool, started, true);
            return Json(result);
        }
        catch (Exception ex)
        {
            Report(tool, started, false, ex.Message);
            throw ToMcpException(ex);
        }
    }

    private Task<string> RunAsync<T>(string tool, Func<T> action, CancellationToken cancellationToken) =>
        RunAsync(tool, () => Task.Run(action, cancellationToken), cancellationToken);

    private void Report(string tool, long started, bool ok, string? error = null)
    {
        var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _activity.Report(tool, ms, ok, error);
        DsViewMcpLog.Write(ok
            ? $"MCP tool '{tool}' completed in {ms} ms."
            : $"MCP tool '{tool}' failed in {ms} ms: {error}");
    }

    private static McpException ToMcpException(Exception ex) => ex switch
    {
        OperationCanceledException => new McpException("The operation was cancelled."),
        DsViewAutomationException or CaptureFormatException or FileNotFoundException => new McpException(ex.Message),
        _ => new McpException(ex.Message),
    };

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonDefaults.Pretty);
}


