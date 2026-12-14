namespace DSViewMCP.Contracts;

public sealed class ServerStatus
{
    public string AppVersion { get; set; } = "";
    public string McpUrl { get; set; } = "";
    public int McpPort { get; set; }
    public bool McpRunning { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public string CaptureDirectory { get; set; } = "";
    public string SettingsPath { get; set; } = "";
    public int CaptureCount { get; set; }
    public string? LastCaptureId { get; set; }
    public DsViewStatus DsView { get; set; } = new();
    public string[] Warnings { get; set; } = [];
}

public sealed class DsViewStatus
{
    public bool Installed { get; set; }
    public string? InstallPath { get; set; }
    public string? ExecutablePath { get; set; }
    public string? Version { get; set; }
    public bool EngineReady { get; set; }
    public string? Device { get; set; }
    public string? Connection { get; set; }
    public string? OperationMode { get; set; }
    public string? SampleRate { get; set; }
    public string? TimeSpan { get; set; }
    public string? State { get; set; }
    public UsbDeviceInfo[] UsbDevices { get; set; } = [];
}

public sealed class UsbDeviceInfo
{
    public string Name { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public string? Manufacturer { get; set; }
    public string Status { get; set; } = "";
    public bool IsDreamSourceLab { get; set; }
}

public sealed class DeviceListResult
{
    public string? SelectedDevice { get; set; }
    public string[] Devices { get; set; } = [];
    public UsbDeviceInfo[] ConnectedInstruments { get; set; } = [];
    public string[] SupportedModels { get; set; } =
    [
        "DSLogic U3Pro16",
        "DSLogic U3Pro32",
        "DSLogic Plus",
        "DSLogic Pro",
        "DSLogic Basic",
        "DSLogic U2Basic",
        "DSCope",
    ];
    public string Notes { get; set; } = "";
}

public sealed class DsViewConfiguration
{
    public string? Device { get; set; }
    public string? OperationMode { get; set; }
    public string? SampleRate { get; set; }
    public long? SampleRateHz { get; set; }
    public string? TimeSpan { get; set; }
    public double? DurationMs { get; set; }
    public int? ChannelMode { get; set; }
    public bool EngineReady { get; set; }
    public bool? Rle { get; set; }
}

public sealed class ConfigureRequest
{
    public string? Device { get; set; }
    public string? OperationMode { get; set; }
    public long? SampleRateHz { get; set; }
    public double? DurationMs { get; set; }
    public int? ChannelMode { get; set; }
    public bool? Rle { get; set; }
}

public sealed class CaptureRequest
{
    public string? Label { get; set; }
    public string? Notes { get; set; }
    public string? Device { get; set; }
    public string? OperationMode { get; set; }
    public long? SampleRateHz { get; set; }
    public double? DurationMs { get; set; }
    public int? ChannelMode { get; set; }
    public bool? UseRle { get; set; }
    public int TimeoutMs { get; set; } = 60_000;
}

public sealed class CaptureSummary
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string? Label { get; set; }
    public string? Notes { get; set; }
    public string Device { get; set; } = "";
    public string OperationMode { get; set; } = "";
    public int ChannelMode { get; set; }
    public int ChannelCount { get; set; }
    public bool Rle { get; set; }
    public long SampleRateHz { get; set; }
    public string SampleRateLabel { get; set; } = "";
    public double DurationMs { get; set; }
    public long SampleCount { get; set; }
    public int TransitionCount { get; set; }
    public long EdgeCount { get; set; }
    public string Directory { get; set; } = "";
    public string CsvPath { get; set; } = "";
    public string? VcdPath { get; set; }
    public ChannelSummary[] Channels { get; set; } = [];
    public string[] Warnings { get; set; } = [];
}

public sealed class ChannelSummary
{
    public int Index { get; set; }
    public long Edges { get; set; }
    public long RisingEdges { get; set; }
    public long FallingEdges { get; set; }
    public int InitialState { get; set; }
    public int FinalState { get; set; }
    public double? FrequencyHz { get; set; }
    public double? DutyCycle { get; set; }
}

public sealed class CaptureOverview
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string? Label { get; set; }
    public string Device { get; set; } = "";
    public string OperationMode { get; set; } = "";
    public int ChannelMode { get; set; }
    public int ChannelCount { get; set; }
    public bool Rle { get; set; }
    public string SampleRateLabel { get; set; } = "";
    public double DurationMs { get; set; }
    public long EdgeCount { get; set; }
    public int TransitionCount { get; set; }
    public int WarningCount { get; set; }
    public bool HasVcd { get; set; }
}

public sealed class CaptureListResult
{
    public CaptureOverview[] Captures { get; set; } = [];
    public int Total { get; set; }
    public string CaptureDirectory { get; set; } = "";
}

public sealed class GetCaptureRequest
{
    public string CaptureId { get; set; } = "";
    public int PreviewPoints { get; set; } = 240;
}

public sealed class DeleteCaptureRequest
{
    public string CaptureId { get; set; } = "";
}

public sealed class CaptureDetail
{
    public CaptureSummary Summary { get; set; } = new();
    public PreviewTransition[] Preview { get; set; } = [];
    public int PreviewTotalTransitions { get; set; }
    public bool PreviewTruncated { get; set; }
    public string[] AvailableExports { get; set; } = ["csv", "vcd", "json"];
}

public sealed class PreviewTransition
{
    public double TimeSeconds { get; set; }
    public int States { get; set; }
}

public sealed class AnalyzeRequest
{
    public string CaptureId { get; set; } = "";
    public int[]? Channels { get; set; }
    public double? StartSeconds { get; set; }
    public double? EndSeconds { get; set; }
    public int? MaxPulses { get; set; }
}

public sealed class AnalyzeResult
{
    public string CaptureId { get; set; } = "";
    public double WindowStartSeconds { get; set; }
    public double WindowEndSeconds { get; set; }
    public long SampleRateHz { get; set; }
    public long SampleCount { get; set; }
    public ChannelMetrics[] Channels { get; set; } = [];
}

public sealed class ChannelMetrics
{
    public int Index { get; set; }
    public long EdgeCount { get; set; }
    public long RisingEdges { get; set; }
    public long FallingEdges { get; set; }
    public int InitialState { get; set; }
    public int FinalState { get; set; }
    public double? FrequencyHz { get; set; }
    public double? PeriodSeconds { get; set; }
    public double? DutyCycle { get; set; }
    public double? MinPulseWidthSeconds { get; set; }
    public double? MaxPulseWidthSeconds { get; set; }
    public double? AveragePulseWidthSeconds { get; set; }
    public PulseSummary[]? Pulses { get; set; }
}

public sealed class PulseSummary
{
    public double StartSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public int State { get; set; }
}

public sealed class ExportRequest
{
    public string CaptureId { get; set; } = "";
    public string Format { get; set; } = "vcd";
    public string? OutputPath { get; set; }
    public int[]? Channels { get; set; }
    public int? ImageWidth { get; set; }
}

public sealed class ExportResult
{
    public string CaptureId { get; set; } = "";
    public string Format { get; set; } = "";
    public string Path { get; set; } = "";
    public long Bytes { get; set; }
    public string? SvgPath { get; set; }
}

public sealed class DecoderInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public string[] Channels { get; set; } = [];
    public string? Path { get; set; }
}

public sealed class DecoderListResult
{
    public DecoderInfo[] Decoders { get; set; } = [];
    public int DsViewDecoderCount { get; set; }
    public string? DsViewDecoderDirectory { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class UartDecodeRequest
{
    public string CaptureId { get; set; } = "";
    public int RxChannel { get; set; }
    public long BaudRate { get; set; } = 115_200;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "none";
    public double StopBits { get; set; } = 1;
    public bool Inverted { get; set; }
    public int MaxFrames { get; set; } = 256;
}

public sealed class SpiDecodeRequest
{
    public string CaptureId { get; set; } = "";
    public int ClockChannel { get; set; }
    public int? MosiChannel { get; set; }
    public int? MisoChannel { get; set; }
    public int? CsChannel { get; set; }
    public bool Cpol { get; set; }
    public bool Cpha { get; set; }
    public int BitsPerWord { get; set; } = 8;
    public string BitOrder { get; set; } = "msb";
    public bool CsActiveLow { get; set; } = true;
    public int MaxWords { get; set; } = 512;
}

public sealed class I2cDecodeRequest
{
    public string CaptureId { get; set; } = "";
    public int SclChannel { get; set; }
    public int SdaChannel { get; set; }
    public int MaxTransfers { get; set; } = 256;
}

public sealed class UartDecodeResult
{
    public string CaptureId { get; set; } = "";
    public long BaudRate { get; set; }
    public int TotalFrames { get; set; }
    public int ErrorFrames { get; set; }
    public UartFrame[] Frames { get; set; } = [];
    public string Summary { get; set; } = "";
    public string[] Warnings { get; set; } = [];
}

public sealed class UartFrame
{
    public double StartSeconds { get; set; }
    public double BitSeconds { get; set; }
    public int Value { get; set; }
    public string Hex { get; set; } = "";
    public string? Char { get; set; }
    public string[] Errors { get; set; } = [];
}

public sealed class SpiDecodeResult
{
    public string CaptureId { get; set; } = "";
    public int TotalWords { get; set; }
    public SpiWord[] Words { get; set; } = [];
    public string Summary { get; set; } = "";
    public string[] Warnings { get; set; } = [];
}

public sealed class SpiWord
{
    public int Index { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public long? Mosi { get; set; }
    public long? Miso { get; set; }
    public string? MosiHex { get; set; }
    public string? MisoHex { get; set; }
    public string? Error { get; set; }
}

public sealed class I2cDecodeResult
{
    public string CaptureId { get; set; } = "";
    public int TotalTransfers { get; set; }
    public I2cTransfer[] Transfers { get; set; } = [];
    public string Summary { get; set; } = "";
    public string[] Warnings { get; set; } = [];
}

public sealed class I2cTransfer
{
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public int? Address { get; set; }
    public string? Direction { get; set; }
    public string[] Bytes { get; set; } = [];
    public bool? Acknowledged { get; set; }
    public string? Error { get; set; }
}



