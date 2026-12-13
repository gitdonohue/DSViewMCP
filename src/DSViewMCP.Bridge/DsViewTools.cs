using System.ComponentModel;
using System.Text.Json;
using DSViewMCP.Contracts;
using ModelContextProtocol.Server;

namespace DSViewMCP.Bridge;

[McpServerToolType]
public sealed class DsViewTools
{
    private readonly ApiClient _api;

    public DsViewTools(ApiClient api)
    {
        _api = api;
    }

    [McpServerTool(Name = "status", ReadOnly = true, Title = "DSView MCP status")]
    [Description("Check the DSView MCP background app, the headless libsigrok4DSL runtime, the connected logic analyser, the current sample rate and window, and any warnings. Call this first when a capture or decode fails.")]
    public Task<string> Status(CancellationToken cancellationToken) =>
        JsonAsync(ApiMethods.Status, null, "status", cancellationToken);

    [McpServerTool(Name = "list_devices", ReadOnly = true, Title = "List logic analysers")]
    [Description("List the devices the headless libsigrok4DSL runtime can select and the DreamSourceLab instruments currently connected over USB. Use 'Demo Device' to exercise the pipeline without hardware.")]
    public Task<string> ListDevices(CancellationToken cancellationToken) =>
        JsonAsync(ApiMethods.ListDevices, null, "list_devices", cancellationToken);

    [McpServerTool(Name = "get_configuration", ReadOnly = true, Title = "Get DSView configuration")]
    [Description("Read the current headless capture configuration: device, sampling rate, capture window and operation mode.")]
    public Task<string> GetConfiguration(CancellationToken cancellationToken) =>
        JsonAsync(ApiMethods.GetConfiguration, null, "get_configuration", cancellationToken);

    [McpServerTool(Name = "configure", Title = "Configure the logic analyser")]
    [Description("Configure the headless capture settings used by the next capture. operationMode is 'buffer' (analyser memory, bounded by durationMs) or 'stream' (samples streamed to the PC). channelMode is the number of enabled channels; fewer channels allow higher sample rates. Capture is headless: the DSView window never needs to open.")]
    public Task<string> Configure(
        [Description("Device name from list_devices, for example 'DSLogic Plus' or 'Demo Device'. Leave null to keep the current device.")] string? device = null,
        [Description("'buffer' for a bounded capture, or 'stream' for continuous capture until stop. Defaults to the app setting.")] string? operationMode = null,
        [Description("Requested sample rate in Hz, for example 1000000 or 50000000. The nearest rate supported by the selected channel mode is used.")] long? sampleRateHz = null,
        [Description("Capture window in milliseconds, for example 100. In buffer mode the analyser stops after this window; in stream mode a matching sample limit stops the transfer.")] double? durationMs = null,
        [Description("Number of enabled channels (1-16). The runtime picks a device channel group that can hold them; fewer channels allow higher sample rates.")] int? channelMode = null,
        CancellationToken cancellationToken = default)
    {
        var request = new ConfigureRequest
        {
            Device = device,
            OperationMode = operationMode,
            SampleRateHz = sampleRateHz,
            DurationMs = durationMs,
            ChannelMode = channelMode,
        };
        return JsonAsync(ApiMethods.Configure, request, "configure", cancellationToken);
    }

    [McpServerTool(Name = "capture", Title = "Capture logic analyser data")]
    [Description("Run a headless capture through DSView's libsigrok4DSL runtime and import it. Returns a captureId plus channel edge counts, estimated frequencies, duty cycles and timing metadata. Use buffer mode with durationMs for a reliable bounded capture. Typical example: sampleRateHz=1000000, durationMs=100, channelMode=8. DSView does not need to be open; only one program can hold the analyser.")]
    public Task<string> Capture(
        [Description("Short human-readable label stored with the capture.")] string? label = null,
        [Description("Optional notes about the signal or test, stored with the capture.")] string? notes = null,
        [Description("Device name from list_devices. Leave null to keep the current device.")] string? device = null,
        [Description("'buffer' or 'stream'. Defaults to the app setting (usually buffer).")] string? operationMode = null,
        [Description("Requested sample rate in Hz. Defaults to the app setting (50 MHz).")] long? sampleRateHz = null,
        [Description("Capture window in milliseconds for buffer mode, or stream duration for stream mode. Defaults to the app setting (100 ms).")] double? durationMs = null,
        [Description("Number of enabled channels (1-16). The runtime picks a device channel group that can hold them. Defaults to the app setting (6).")] int? channelMode = null,
        [Description("Maximum time to wait for the capture, in milliseconds.")] int timeoutMs = 60000,
        CancellationToken cancellationToken = default)
    {
        var request = new CaptureRequest
        {
            Label = label,
            Notes = notes,
            Device = device,
            OperationMode = operationMode,
            SampleRateHz = sampleRateHz,
            DurationMs = durationMs,
            ChannelMode = channelMode,
            TimeoutMs = timeoutMs,
        };
        return JsonAsync(ApiMethods.RunCapture, request, "capture", cancellationToken);
    }

    [McpServerTool(Name = "list_captures", ReadOnly = true, Title = "List saved captures")]
    [Description("List captures previously imported by DSView MCP, newest first, with their ids and summary metrics.")]
    public Task<string> ListCaptures(
        [Description("Maximum number of captures to return (1-500).")] int limit = 20,
        CancellationToken cancellationToken = default) =>
        JsonAsync(ApiMethods.ListCaptures, new { limit }, "list_captures", cancellationToken);

    [McpServerTool(Name = "get_capture", ReadOnly = true, Title = "Get a capture")]
    [Description("Get one capture's metadata, per-channel edge counts, estimated frequency/duty cycle and a compact preview of its transitions. Use a small previewPoints value for a quick look.")]
    public Task<string> GetCapture(
        [Description("Capture id returned by capture or list_captures.")] string captureId,
        [Description("Maximum number of preview transitions (10-2000).")] int previewPoints = 200,
        CancellationToken cancellationToken = default) =>
        JsonAsync(ApiMethods.GetCapture, new GetCaptureRequest { CaptureId = captureId, PreviewPoints = previewPoints }, "get_capture", cancellationToken);

    [McpServerTool(Name = "analyze_capture", ReadOnly = true, Title = "Measure signal timing")]
    [Description("Measure edges, frequency, period, duty cycle and pulse widths for selected channels inside an optional time window. This is useful for checking a clock, PWM output, reset pulse or bus idle time.")]
    public Task<string> AnalyzeCapture(
        [Description("Capture id.")] string captureId,
        [Description("Zero-based channel indices to analyze. Omit to analyze all channels.")] int[]? channels = null,
        [Description("Start of the analysis window in seconds. Omit for the beginning of the capture.")] double? startSeconds = null,
        [Description("End of the analysis window in seconds. Omit for the end of the capture.")] double? endSeconds = null,
        [Description("Include up to this many pulse start/duration pairs per channel. Omit for metrics only.")] int? maxPulses = null,
        CancellationToken cancellationToken = default)
    {
        var request = new AnalyzeRequest
        {
            CaptureId = captureId,
            Channels = channels,
            StartSeconds = startSeconds,
            EndSeconds = endSeconds,
            MaxPulses = maxPulses,
        };
        return JsonAsync(ApiMethods.AnalyzeCapture, request, "analyze_capture", cancellationToken);
    }

    [McpServerTool(Name = "export_capture", Title = "Export a capture file")]
    [Description("Export a stored capture as VCD (for GTKWave/Sigrok/PulseView), normalized CSV, or JSON. By default the file is written into the capture's folder.")]
    public Task<string> ExportCapture(
        [Description("Capture id.")] string captureId,
        [Description("Format: 'vcd', 'csv' or 'json'.")] string format = "vcd",
        [Description("Optional absolute output path. The capture folder is used when omitted.")] string? outputPath = null,
        [Description("Optional channel indices to export. Omit for all channels.")] int[]? channels = null,
        CancellationToken cancellationToken = default)
    {
        var request = new ExportRequest
        {
            CaptureId = captureId,
            Format = format,
            OutputPath = outputPath,
            Channels = channels,
        };
        return JsonAsync(ApiMethods.ExportCapture, request, "export_capture", cancellationToken);
    }

    [McpServerTool(Name = "list_decoders", ReadOnly = true, Title = "List protocol decoders")]
    [Description("List the built-in decoders (UART, SPI, I2C) and the protocol decoder catalogue bundled with the installed DSView. Use the built-in decoders on a capture id with decode_uart, decode_spi or decode_i2c.")]
    public Task<string> ListDecoders(CancellationToken cancellationToken) =>
        JsonAsync(ApiMethods.ListDecoders, null, "list_decoders", cancellationToken);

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
        CancellationToken cancellationToken = default)
    {
        var request = new UartDecodeRequest
        {
            CaptureId = captureId,
            RxChannel = rxChannel,
            BaudRate = baudRate,
            DataBits = dataBits,
            Parity = parity,
            StopBits = stopBits,
            Inverted = inverted,
            MaxFrames = maxFrames,
        };
        return JsonAsync(ApiMethods.DecodeUart, request, "decode_uart", cancellationToken);
    }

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
        CancellationToken cancellationToken = default)
    {
        var request = new SpiDecodeRequest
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
        };
        return JsonAsync(ApiMethods.DecodeSpi, request, "decode_spi", cancellationToken);
    }

    [McpServerTool(Name = "decode_i2c", ReadOnly = true, Title = "Decode I2C")]
    [Description("Decode I2C transfers from SCL and SDA channels. The result includes start/stop timing, 7-bit address, read/write direction, data bytes and ACK/NACK state.")]
    public Task<string> DecodeI2c(
        [Description("Capture id.")] string captureId,
        [Description("I2C SCL channel.")] int sclChannel,
        [Description("I2C SDA channel.")] int sdaChannel,
        [Description("Maximum transfers to return.")] int maxTransfers = 256,
        CancellationToken cancellationToken = default)
    {
        var request = new I2cDecodeRequest
        {
            CaptureId = captureId,
            SclChannel = sclChannel,
            SdaChannel = sdaChannel,
            MaxTransfers = maxTransfers,
        };
        return JsonAsync(ApiMethods.DecodeI2c, request, "decode_i2c", cancellationToken);
    }

    [McpServerTool(Name = "open_dsview", Title = "Show the DSView window")]
    [Description("Launch the optional DSView viewer for visual inspection. Capture itself is headless and does not need the DSView window.")]
    public Task<string> OpenDsView(CancellationToken cancellationToken) =>
        JsonAsync(ApiMethods.ShowDsView, null, "open_dsview", cancellationToken);

    [McpServerTool(Name = "delete_capture", Destructive = true, Title = "Delete a capture")]
    [Description("Permanently delete a stored capture and its files. Ask the user before deleting a capture they may still need.")]
    public Task<string> DeleteCapture(
        [Description("Capture id to delete.")] string captureId,
        CancellationToken cancellationToken = default) =>
        JsonAsync(ApiMethods.DeleteCapture, new DeleteCaptureRequest { CaptureId = captureId }, "delete_capture", cancellationToken);

    private async Task<string> JsonAsync(string method, object? parameters, string tool, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _api.CallAsync(method, parameters, tool, cancellationToken).ConfigureAwait(false);
            return result is null
                ? "{}"
                : JsonSerializer.Serialize(result.Value, JsonDefaults.Pretty);
        }
        catch (ApiException ex)
        {
            // The SDK turns unhandled tool exceptions into a generic client-visible error. Returning
            // the actionable message as text keeps it useful to the model and to the user.
            return $"DSView MCP could not complete '{tool}': {ex.Message} (code: {ex.Code})";
        }
        catch (OperationCanceledException)
        {
            return $"DSView MCP cancelled '{tool}'.";
        }
    }
}



