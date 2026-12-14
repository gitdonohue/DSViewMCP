using System.Diagnostics;
using System.Text.Json;

namespace DSViewMCP.Engine;

public sealed class DsViewSessionInfo
{
    public bool EngineReady { get; init; }
    public string? Version { get; init; }
    public string? Device { get; init; }
    public string? Connection { get; init; }
    public string? TimeSpan { get; init; }
    public string? SampleRate { get; init; }
}

public sealed class DsViewConfigureOutcome
{
    public DsViewSessionInfo Info { get; init; } = new();
    public string OperationMode { get; init; } = "buffer";
    public int ChannelMode { get; init; } = 16;
    public bool Rle { get; init; }
    public string[] Warnings { get; init; } = [];
}

public sealed class DsViewController : IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly CaptureRepository _repository;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly NativeDsLogicEngine _engine;
    private NativeRuntimeLocation _runtime;
    private DsViewInstallation _dsViewViewer;
    private NativeDeviceInfo[] _cachedDevices = [];
    private DateTimeOffset _cachedDevicesAt;
    private UsbDeviceInfo[] _cachedUsb = [];
    private DateTimeOffset _cachedUsbAt;
    private string? _device;
    private string _operationMode;
    private int _channelMode;
    private bool _useRle;
    private long _sampleRateHz;
    private double _durationMs;
    private string? _lastCaptureId;
    private CancellationTokenSource? _currentOperation;
    private int _captureCount = -1;
    private DateTimeOffset _captureCountAt;

    public DsViewController()
    {
        _settingsStore = new SettingsStore();
        _repository = new CaptureRepository(_settingsStore.Current.CaptureDirectory);
        _runtime = NativeRuntimeLocator.Find(_settingsStore.Current.NativeRuntimeDirectory);
        _engine = new NativeDsLogicEngine(_runtime);
        _dsViewViewer = DsViewLocator.Find(_settingsStore.Current.DsViewPath);
        _operationMode = NormalizeMode(_settingsStore.Current.DefaultOperationMode);
        _channelMode = _settingsStore.Current.DefaultChannelMode;
        _useRle = _settingsStore.Current.DefaultRle;
        _sampleRateHz = _settingsStore.Current.DefaultSampleRateHz;
        _durationMs = _settingsStore.Current.DefaultDurationMs;
        _lastCaptureId = _repository.GetLatestSummary()?.Id;
        CleanStaging();

        DsViewMcpLog.Write($"Controller ready (headless). runtime='{_runtime.Directory}', captures='{_repository.RootDirectory}'.");
        _ = LoadDevicesQuietlyAsync();
    }

    public AppSettings Settings => _settingsStore.Current;
    public SettingsStore SettingsStore => _settingsStore;
    public string CaptureDirectory => _repository.RootDirectory;
    public string? LastCaptureId => _lastCaptureId;
    public DsViewInstallation Installation => _dsViewViewer;
    public NativeRuntimeLocation Runtime => _runtime;
    public bool IsBusy => _engine.IsCapturing || _operationLock.CurrentCount == 0;
    public bool EngineReady => _engine.Available;
    public string McpUrl { get; set; } = "";
    public int McpPort { get; set; }
    public bool McpRunning { get; set; }
    public string? McpError { get; set; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public event EventHandler? StateChanged;
    public event EventHandler<CaptureSummary>? CaptureCompleted;
    public event EventHandler<NativeCaptureProgress>? LiveCaptureUpdated;

    public async Task<UsbDeviceInfo[]> GetUsbDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (DateTimeOffset.UtcNow - _cachedUsbAt < TimeSpan.FromSeconds(5))
        {
            return _cachedUsb;
        }

        try
        {
            _cachedUsb = await Task.Run(UsbDeviceScanner.Scan, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(8), cancellationToken)
                .ConfigureAwait(false);
            _cachedUsbAt = DateTimeOffset.UtcNow;
            return _cachedUsb;
        }
        catch (Exception ex)
        {
            DsViewMcpLog.Write("USB scan failed: " + ex.Message);
            return _cachedUsb;
        }
    }

    public async Task<DsViewStatus> GetDsViewStatusAsync(CancellationToken cancellationToken = default)
    {
        var usb = await GetUsbDevicesAsync(cancellationToken).ConfigureAwait(false);
        var devices = await TryGetDevicesAsync(cancellationToken).ConfigureAwait(false);
        if (devices.Length > 0 && string.IsNullOrWhiteSpace(_device))
        {
            _device = devices.FirstOrDefault(d => !d.IsDemo)?.Model ?? devices[0].Model;
        }

        return new DsViewStatus
        {
            Installed = _runtime.Found && _engine.LoadError is null,
            InstallPath = _runtime.Directory,
            ExecutablePath = _runtime.RuntimeDll,
            Version = _engine.Version,
            EngineReady = _engine.Available,
            Device = _device ?? devices.FirstOrDefault()?.Model,
            Connection = _engine.Available ? "Headless libsigrok4DSL" : null,
            OperationMode = _operationMode,
            SampleRate = _sampleRateHz > 0 ? SiUnits.FormatFrequency(_sampleRateHz) : null,
            TimeSpan = _durationMs > 0 ? SiUnits.FormatTimeSpan(_durationMs / 1000) : null,
            State = _engine.IsCapturing ? "Capturing" : "Idle",
            UsbDevices = usb,
        };
    }

    public async Task<DsViewConfiguration> GetConfigurationAsync(CancellationToken cancellationToken = default)
    {
        var devices = await TryGetDevicesAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(_device))
        {
            _device = devices.FirstOrDefault(d => !d.IsDemo)?.Model ?? devices.FirstOrDefault()?.Model;
        }

        return BuildConfiguration();
    }

    public async Task<DeviceListResult> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        var devices = await TryGetDevicesAsync(cancellationToken).ConfigureAwait(false);
        var usb = await GetUsbDevicesAsync(cancellationToken).ConfigureAwait(false);
        var names = devices.Select(d => d.Model).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new DeviceListResult
        {
            SelectedDevice = _device ?? names.FirstOrDefault(),
            Devices = [.. names],
            ConnectedInstruments = usb,
            Notes = !_runtime.Found || !_engine.Available
                ? "Headless runtime unavailable: " + (_engine.LoadError ?? "libsigrok4DSL.dll or its res folder was not found.")
                : "Capture runs headlessly through DSView's libsigrok4DSL runtime. DSView does not need to be open.",
        };
    }

    public async Task<DsViewConfigureOutcome> ConfigureAsync(ConfigureRequest request, CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _currentOperation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var warnings = new List<string>();
            var devices = await _engine.GetDevicesAsync(_currentOperation.Token).ConfigureAwait(false);
            var device = ChooseDevice(devices, request.Device ?? _device);
            var operationMode = NormalizeMode(request.OperationMode ?? _operationMode);
            var channelCount = NormalizeChannelCount(request.ChannelMode ?? _channelMode);
            var useRle = request.Rle ?? _useRle;
            if (device.IsDemo)
            {
                useRle = false;
            }

            var sampleRate = request.SampleRateHz is > 0
                ? SiUnits.NearestSupportedSampleRate(request.SampleRateHz.Value, channelCount, operationMode)
                : _sampleRateHz;

            if (device.IsDemo)
            {
                sampleRate = 25_000_000;
                warnings.Add("The Demo Device uses its fixed protocol stimulus; sample rate and window are not configurable.");
            }

            var durationMs = request.DurationMs is > 0 ? request.DurationMs.Value : _durationMs;
            if (device.IsDemo)
            {
                durationMs = 5.24;
            }

            lock (_stateLock)
            {
                _device = device.Model;
                _operationMode = operationMode;
                _channelMode = channelCount;
                _useRle = useRle;
                _sampleRateHz = sampleRate;
                _durationMs = Math.Clamp(durationMs, 0.01, 600_000);
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
            return new DsViewConfigureOutcome
            {
                Info = BuildSessionInfo(device),
                OperationMode = operationMode,
                ChannelMode = channelCount,
                Rle = useRle,
                Warnings = [.. warnings],
            };
        }
        finally
        {
            _currentOperation?.Dispose();
            _currentOperation = null;
            _operationLock.Release();
        }
    }

    public async Task<CaptureRecord> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        EventHandler<NativeCaptureProgress>? progressHandler = null;
        try
        {
            _currentOperation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = _currentOperation.Token;
            var settings = _settingsStore.Current;
            var devices = await _engine.GetDevicesAsync(token).ConfigureAwait(false);
            var device = ChooseDevice(devices, request.Device ?? _device);
            var operationMode = NormalizeMode(request.OperationMode ?? _operationMode ?? settings.DefaultOperationMode);
            var channelCount = NormalizeChannelCount(request.ChannelMode ?? _channelMode);
            var sampleRate = request.SampleRateHz is > 0
                ? SiUnits.NearestSupportedSampleRate(request.SampleRateHz.Value, channelCount, operationMode)
                : _sampleRateHz;
            var durationMs = request.DurationMs is > 0 ? request.DurationMs.Value : _durationMs;
            var useRle = request.UseRle ?? _useRle;
            if (device.IsDemo)
            {
                sampleRate = 25_000_000;
                durationMs = 5.24;
                useRle = false;
            }

            var effective = new CaptureRequest
            {
                Label = request.Label,
                Notes = request.Notes,
                Device = device.Model,
                OperationMode = device.IsDemo ? "demo" : operationMode,
                SampleRateHz = sampleRate,
                DurationMs = durationMs,
                ChannelMode = channelCount,
                UseRle = useRle,
                TimeoutMs = request.TimeoutMs,
            };

            DsViewMcpLog.Write($"Headless capture requested: {effective.OperationMode} {durationMs} ms at {sampleRate} Hz, {channelCount} ch, RLE={useRle}, device='{device.Model}'.");
            StateChanged?.Invoke(this, EventArgs.Empty);
            if (LiveCaptureUpdated is not null)
            {
                progressHandler = (_, progress) => LiveCaptureUpdated?.Invoke(this, progress);
                _engine.CaptureProgress += progressHandler;
            }

            var result = await _engine.CaptureAsync(new NativeCaptureRequest
            {
                Device = device.Model,
                OperationMode = effective.OperationMode,
                SampleRateHz = sampleRate,
                DurationMs = durationMs,
                ChannelCount = channelCount,
                UseRle = useRle,
                TimeoutMs = request.TimeoutMs,
            }, token).ConfigureAwait(false);

            var record = _repository.SaveNativeCapture(
                result.Capture,
                effective,
                result.Device,
                result.OperationMode,
                result.ChannelMode,
                result.Rle,
                result.Warnings);

            lock (_stateLock)
            {
                _device = result.Device;
                _operationMode = result.OperationMode;
                _channelMode = result.ChannelMode;
                _useRle = result.Rle;
                _sampleRateHz = result.SampleRateHz;
                _durationMs = durationMs;
            }

            _lastCaptureId = record.Summary.Id;
            _captureCount = -1;
            DsViewMcpLog.Write($"Headless capture saved: {record.Summary.Id} ({record.Summary.SampleCount:N0} samples, {record.Summary.EdgeCount:N0} edges).");
            CaptureCompleted?.Invoke(this, record.Summary);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return record;
        }
        finally
        {
            if (progressHandler is not null)
            {
                _engine.CaptureProgress -= progressHandler;
            }

            _currentOperation?.Dispose();
            _currentOperation = null;
            _operationLock.Release();
        }
    }

    public Task ShowDsViewAsync(CancellationToken cancellationToken = default)
    {
        LaunchDsView(null);
        return Task.CompletedTask;
    }

    public string OpenCaptureInDsView(string captureId)
    {
        var record = _repository.Load(captureId);
        var path = Path.Combine(record.Summary.Directory, "capture.dsl");
        CaptureExporter.WriteDsView(record.Capture, path, record.Summary.CreatedAt);
        LaunchDsView(path);
        return path;
    }

    private void LaunchDsView(string? filePath)
    {
        _dsViewViewer = DsViewLocator.Find(_settingsStore.Current.DsViewPath);
        if (!_dsViewViewer.IsInstalled)
        {
            throw new DsViewAutomationException("not-installed",
                "DSView is not installed. Install it to use the visual viewer; headless capture does not require it.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _dsViewViewer.ExecutablePath!,
            WorkingDirectory = _dsViewViewer.InstallDirectory!,
            UseShellExecute = true,
        };
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            startInfo.Arguments = $"\"{filePath}\"";
        }

        Process.Start(startInfo);
    }

    public IReadOnlyList<CaptureSummary> ListCaptures(int limit = 50) => _repository.List(limit);

    public CaptureListResult GetCaptureList(int limit = 50)
    {
        var captures = _repository.List(limit);
        return new CaptureListResult
        {
            Captures = captures.Select(c => new CaptureOverview
            {
                Id = c.Id,
                CreatedAt = c.CreatedAt,
                Label = c.Label,
                Device = c.Device,
                OperationMode = c.OperationMode,
                ChannelMode = c.ChannelMode,
                ChannelCount = c.ChannelCount,
                Rle = c.Rle,
                SampleRateLabel = c.SampleRateLabel,
                DurationMs = c.DurationMs,
                EdgeCount = c.EdgeCount,
                TransitionCount = c.TransitionCount,
                WarningCount = c.Warnings.Length,
                HasVcd = !string.IsNullOrWhiteSpace(c.VcdPath),
            }).ToArray(),
            Total = captures.Count,
            CaptureDirectory = CaptureDirectory,
        };
    }

    public CaptureDetail GetCapture(string id, int previewPoints = 240)
    {
        var record = _repository.Load(id);
        var preview = record.Capture.BuildPreview(Math.Clamp(previewPoints, 10, 20_000));
        var total = record.Capture.Transitions.Length;
        return new CaptureDetail
        {
            Summary = record.Summary,
            Preview = preview,
            PreviewTotalTransitions = total,
            PreviewTruncated = total > preview.Length,
        };
    }

    public AnalyzeResult Analyze(AnalyzeRequest request)
    {
        var record = _repository.Load(request.CaptureId);
        var start = request.StartSeconds ?? 0;
        var end = request.EndSeconds ?? record.Capture.DurationSeconds;
        if (end <= start)
        {
            throw new CaptureFormatException("endSeconds must be greater than startSeconds.");
        }

        var channels = request.Channels is { Length: > 0 }
            ? request.Channels.Distinct().ToArray()
            : Enumerable.Range(0, record.Capture.ChannelCount).ToArray();

        return new AnalyzeResult
        {
            CaptureId = request.CaptureId,
            WindowStartSeconds = Math.Max(0, start),
            WindowEndSeconds = Math.Min(record.Capture.DurationSeconds, end),
            SampleRateHz = record.Capture.SampleRateHz,
            SampleCount = record.Capture.SampleCount,
            Channels = channels.Select(ch => record.Capture.ComputeMetrics(ch, start, end, request.MaxPulses)).ToArray(),
        };
    }

    public ExportResult Export(ExportRequest request) => _repository.Export(request.CaptureId, request);

    public void DeleteCapture(string id) => _repository.Delete(id);

    public UartDecodeResult DecodeUart(UartDecodeRequest request) =>
        new LogicDecoders(_repository.Load(request.CaptureId).Capture).DecodeUart(request);

    public SpiDecodeResult DecodeSpi(SpiDecodeRequest request) =>
        new LogicDecoders(_repository.Load(request.CaptureId).Capture).DecodeSpi(request);

    public I2cDecodeResult DecodeI2c(I2cDecodeRequest request) =>
        new LogicDecoders(_repository.Load(request.CaptureId).Capture).DecodeI2c(request);

    public DecoderListResult GetDecoders()
    {
        var list = new List<DecoderInfo>
        {
            new() { Id = "uart", Name = "UART", Kind = "built-in", Description = "Async serial: baud, data bits, parity, stop bits, inversion.", Channels = ["rx"] },
            new() { Id = "spi", Name = "SPI", Kind = "built-in", Description = "Clock, MOSI/MISO and optional CS with CPOL/CPHA.", Channels = ["clock", "mosi", "miso", "cs"] },
            new() { Id = "i2c", Name = "I2C", Kind = "built-in", Description = "START/STOP, 7-bit addresses, data bytes and ACK/NACK.", Channels = ["scl", "sda"] },
        };

        var decoderDir = _dsViewViewer.DecoderDirectory;
        var count = 0;
        if (!string.IsNullOrWhiteSpace(decoderDir) && Directory.Exists(decoderDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(decoderDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var init = Path.Combine(dir, "__init__.py");
                if (!File.Exists(init))
                {
                    continue;
                }

                count++;
                var name = Path.GetFileName(dir);
                string? description = null;
                try
                {
                    var text = File.ReadAllText(init);
                    var nameMatch = System.Text.RegularExpressions.Regex.Match(text, @"decoder\.name\s*=\s*['""](?<v>[^'""]+)['""]");
                    if (nameMatch.Success)
                    {
                        name = nameMatch.Groups["v"].Value.Trim();
                    }

                    var descMatch = System.Text.RegularExpressions.Regex.Match(text, @"decoder\.desc\s*=\s*['""](?<v>[^'""]+)['""]");
                    if (descMatch.Success)
                    {
                        description = descMatch.Groups["v"].Value.Trim();
                    }
                }
                catch
                {
                    // Folder name is a usable fallback.
                }

                if (!list.Any(d => string.Equals(d.Id, Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(new DecoderInfo
                    {
                        Id = Path.GetFileName(dir),
                        Name = name,
                        Kind = "dsview",
                        Description = description ?? "Bundled with DSView.",
                        Channels = [],
                    });
                }
            }
        }

        return new DecoderListResult
        {
            Decoders = [.. list],
            DsViewDecoderCount = count,
            DsViewDecoderDirectory = decoderDir,
            Notes = "Built-in decoders run on captures imported by DSView MCP. DSView's bundled decoder catalogue is listed for reference.",
        };
    }

    public void SaveSettings(AppSettings settings)
    {
        _settingsStore.Save(settings);
        _repository.SetRootDirectory(settings.CaptureDirectory);
        _useRle = settings.DefaultRle;
        _dsViewViewer = DsViewLocator.Find(settings.DsViewPath);
        var newRuntime = NativeRuntimeLocator.Find(settings.NativeRuntimeDirectory);
        if (!string.Equals(newRuntime.Directory, _runtime.Directory, StringComparison.OrdinalIgnoreCase))
        {
            // The native library is loaded once per process, so a different runtime folder takes
            // effect on the next start. Status keeps reporting the runtime actually in use.
            DsViewMcpLog.Write("Native runtime path changed; restart DSView MCP to load the new runtime.");
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CancelCurrent()
    {
        try
        {
            _currentOperation?.Cancel();
        }
        catch
        {
            // Already disposed.
        }
    }

    public async Task<ServerStatus> BuildServerStatusAsync(CancellationToken cancellationToken = default)
    {
        var dsview = await GetDsViewStatusAsync(cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>();
        if (!_runtime.Found)
        {
            warnings.Add("The headless DSView runtime was not found. Expected third_party\\dsview-native\\libsigrok4dsl.dll or DsViewNative next to the app.");
        }
        else if (!string.IsNullOrWhiteSpace(_engine.LoadError))
        {
            warnings.Add(_engine.LoadError!);
        }

        if (dsview.UsbDevices.Length == 0)
        {
            warnings.Add("No DreamSourceLab USB instrument is present. Connect the analyser and check its WinUSB driver.");
        }

        if (!McpRunning)
        {
            warnings.Add(McpError is { Length: > 0 }
                ? "The MCP HTTP server is not running: " + McpError
                : "The MCP HTTP server is not running.");
        }

        return new ServerStatus
        {
            AppVersion = typeof(DsViewController).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            McpUrl = McpUrl,
            McpPort = McpPort,
            McpRunning = McpRunning,
            StartedAt = StartedAt,
            CaptureDirectory = CaptureDirectory,
            SettingsPath = AppPaths.SettingsFile,
            CaptureCount = GetCaptureCount(),
            LastCaptureId = _lastCaptureId,
            DsView = dsview,
            Warnings = [.. warnings],
        };
    }

    public DsViewConfiguration BuildConfiguration()
    {
        return new DsViewConfiguration
        {
            Device = _device,
            OperationMode = _operationMode,
            SampleRate = _sampleRateHz > 0 ? SiUnits.FormatFrequency(_sampleRateHz) : null,
            SampleRateHz = _sampleRateHz,
            TimeSpan = _durationMs > 0 ? SiUnits.FormatTimeSpan(_durationMs / 1000) : null,
            DurationMs = _durationMs,
            ChannelMode = _channelMode,
            EngineReady = _engine.Available,
            Rle = _useRle,
        };
    }

    private DsViewSessionInfo BuildSessionInfo(NativeDeviceInfo device) => new()
    {
        EngineReady = _engine.Available,
        Version = _engine.Version,
        Device = device.Model,
        Connection = "Headless libsigrok4DSL",
        TimeSpan = _durationMs > 0 ? SiUnits.FormatTimeSpan(_durationMs / 1000) : null,
        SampleRate = _sampleRateHz > 0 ? SiUnits.FormatFrequency(_sampleRateHz) : null,
    };

    private async Task<NativeDeviceInfo[]> TryGetDevicesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var devices = await _engine.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
            lock (_stateLock)
            {
                _cachedDevices = devices;
                _cachedDevicesAt = DateTimeOffset.UtcNow;
            }

            return devices;
        }
        catch (Exception ex)
        {
            DsViewMcpLog.Write("Device list failed: " + ex.Message);
            lock (_stateLock)
            {
                return _cachedDevices;
            }
        }
    }

    private async Task LoadDevicesQuietlyAsync()
    {
        try
        {
            var devices = await _engine.GetDevicesAsync();
            lock (_stateLock)
            {
                _cachedDevices = devices;
                _cachedDevicesAt = DateTimeOffset.UtcNow;
                _device ??= devices.FirstOrDefault(d => !d.IsDemo)?.Model ?? devices.FirstOrDefault()?.Model;
            }
        }
        catch
        {
            // The status page reports the load error.
        }
    }

    private static NativeDeviceInfo ChooseDevice(NativeDeviceInfo[] devices, string? requested)
    {
        if (devices.Length == 0)
        {
            throw new DsViewAutomationException("no-device",
                "No DSLogic or Demo device was found. Connect the analyser and check its WinUSB driver.");
        }

        if (!string.IsNullOrWhiteSpace(requested))
        {
            var n = Normalize(requested);
            var match = devices.FirstOrDefault(d => Normalize(d.Model).Contains(n) || n.Contains(Normalize(d.Model)));
            if (match is not null)
            {
                return match;
            }

            throw new DsViewAutomationException("device-not-found",
                $"Device '{requested}' was not found. Available: {string.Join(", ", devices.Select(d => d.Model))}.");
        }

        return devices.FirstOrDefault(d => !d.IsDemo) ?? devices[0];
    }

    private static int NormalizeChannelCount(int requested) => Math.Clamp(requested, 1, 16);

    private static string NormalizeMode(string? mode) =>
        string.Equals(mode, "stream", StringComparison.OrdinalIgnoreCase) ? "stream" : "buffer";

    private static string Normalize(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private int GetCaptureCount()
    {
        if (_captureCount >= 0 && DateTimeOffset.UtcNow - _captureCountAt < TimeSpan.FromSeconds(5))
        {
            return _captureCount;
        }

        _captureCount = Directory.Exists(CaptureDirectory)
            ? Directory.EnumerateDirectories(CaptureDirectory).Count(d => File.Exists(Path.Combine(d, "capture.json")))
            : 0;
        _captureCountAt = DateTimeOffset.UtcNow;
        return _captureCount;
    }

    private void CleanStaging()
    {
        try
        {
            if (!Directory.Exists(AppPaths.StagingDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(AppPaths.StagingDirectory))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1))
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // Best effort.
        }
    }

    public void Dispose()
    {
        _currentOperation?.Cancel();
        _currentOperation?.Dispose();
        _engine.Dispose();
        _operationLock.Dispose();
    }
}





