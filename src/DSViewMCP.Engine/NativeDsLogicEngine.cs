using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DSViewMCP.Engine;

public sealed class NativeCaptureRequest
{
    public string? Device { get; init; }
    public string OperationMode { get; init; } = "buffer";
    public long SampleRateHz { get; init; } = 50_000_000;
    public double DurationMs { get; init; } = 100;
    public int ChannelCount { get; init; } = 6;
    public bool UseRle { get; init; }
    public int TimeoutMs { get; init; } = 60_000;
}

public sealed class NativeCaptureResult
{
    public required LogicCapture Capture { get; init; }
    public required long SampleRateHz { get; init; }
    public required int ChannelCount { get; init; }
    public required string Device { get; init; }
    public required string OperationMode { get; init; }
    public required int ChannelMode { get; init; }
    public bool Rle { get; init; }
    public string[] Warnings { get; init; } = [];
}

public sealed class NativeCaptureProgress
{
    public long SampleCount { get; init; }
    public long SampleRateHz { get; init; }
    public int ChannelCount { get; init; }
    public Transition[] NewTransitions { get; init; } = [];
}

/// <summary>
/// Headless DSLogic acquisition through the DSView libsigrok4DSL runtime. All calls are serialized
/// because the native library keeps process-global device state.
/// </summary>
public sealed class NativeDsLogicEngine : IDisposable
{
    private const long MaxSamples = 50_000_000;
    private const long MaxRleSamples = 16L * 1024 * 1024 * 1024;
    private readonly NativeRuntimeLocation _location;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private NativeDeviceInfo[] _devices = [];
    private DateTimeOffset _devicesAt;
    private bool _initialized;
    private string? _loadError;
    private bool _disposed;
    private volatile bool _capturing;
    private NativeDsLogicApi.DatafeedCallback? _activeCallback;

    public NativeDsLogicEngine(NativeRuntimeLocation location)
    {
        _location = location;
    }

    public bool Available => _location.Found && _loadError is null;
    public string? LoadError => _loadError;
    public string? RuntimeDirectory => _location.Directory;
    public string? RuntimeDll => _location.RuntimeDll;
    public string? Version { get; private set; }
    public bool IsCapturing => _capturing;
    public event EventHandler<NativeCaptureProgress>? CaptureProgress;

    public NativeDeviceInfo[] Devices
    {
        get
        {
            lock (_stateLock)
            {
                return _devices;
            }
        }
    }

    public async Task<NativeDeviceInfo[]> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(GetDevicesCore, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NativeCaptureResult> CaptureAsync(NativeCaptureRequest request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _capturing = true;
            return await Task.Run(() => CaptureCore(request, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _capturing = false;
            _gate.Release();
        }
    }

    private NativeDeviceInfo[] GetDevicesCore()
    {
        if (_devices.Length > 0 && DateTimeOffset.UtcNow - _devicesAt < TimeSpan.FromSeconds(4))
        {
            return _devices;
        }

        EnsureInitialized();
        var devices = NativeDsLogicApi.GetDevices();
        lock (_stateLock)
        {
            _devices = devices;
            _devicesAt = DateTimeOffset.UtcNow;
        }

        return devices;
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        if (!_location.Found)
        {
            throw new DsViewAutomationException("headless-runtime",
                "The headless DSView runtime was not found. Expected libsigrok4dsl.dll and its res folder next to the app or in third_party\\dsview-native.");
        }

        try
        {
            NativeDsLogicApi.Load(_location.Directory!);
            NativeDsLogicApi.SetFirmwareDirectory(_location.ResourceDirectory!);
            var rc = NativeDsLogicApi.Init();
            if (rc != 0)
            {
                throw new DsViewAutomationException("headless-init", $"ds_lib_init failed with code {rc}.");
            }

            Version = NativeDsLogicApi.Version();
            _initialized = true;
            DsViewMcpLog.Write($"Headless runtime loaded from '{_location.Directory}', version='{Version}'.");
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
            DsViewMcpLog.Write("Headless runtime load failed: " + ex);
            throw new DsViewAutomationException("headless-runtime", "Could not load the headless DSView runtime: " + ex.Message, ex);
        }
    }

    private NativeCaptureResult CaptureCore(NativeCaptureRequest request, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        var devices = GetDevicesCore();
        var device = ChooseDevice(devices, request.Device);
        var isDemo = device.IsDemo;
        var operationMode = request.OperationMode.Equals("stream", StringComparison.OrdinalIgnoreCase) ? "stream" : "buffer";
        var channelCount = ChooseChannelCount(request.ChannelCount);
        var channelGroupCount = ChannelGroupCount(channelCount, operationMode);
        var channelModeCode = ChannelModeCode(operationMode, channelGroupCount);
        var warnings = new List<string>();

        var rc = NativeDsLogicApi.ActiveDevice(device.Handle);
        if (rc != 0)
        {
            throw new DsViewAutomationException("headless-open",
                $"Could not open '{device.Model}' (native code {rc}). Is DSView or another capture program using the analyser?");
        }

        try
        {
            WaitForDevice(cancellationToken);
            var sampleRate = isDemo
                ? (long)Math.Max(NativeDsLogicApi.GetUInt64Config(NativeDsLogicApi.ConfSamplerate), 25_000_000UL)
                : SiUnits.NearestSupportedSampleRate(request.SampleRateHz, channelCount, operationMode);

            if (!isDemo)
            {
                var operationRc = NativeDsLogicApi.SetInt16Config(NativeDsLogicApi.ConfOperationMode, operationMode == "stream" ? (short)1 : (short)0);
                NativeDsLogicApi.SetStopOption(1);
                var modeRc = NativeDsLogicApi.SetInt16Config(NativeDsLogicApi.ConfChannelMode, channelModeCode);
                var operationReadback = NativeDsLogicApi.GetInt16Config(NativeDsLogicApi.ConfOperationMode);
                var channelReadback = NativeDsLogicApi.GetInt16Config(NativeDsLogicApi.ConfChannelMode);
                DsViewMcpLog.Write($"Native config: mode rc={operationRc} readback={operationReadback}, channel rc={modeRc} readback={channelReadback}, rate={sampleRate}.");
                if (modeRc != 0)
                {
                    throw new DsViewAutomationException("headless-config", $"DSView rejected the {channelCount}-channel mode (native code {modeRc}).");
                }
            }

            var rateRc = NativeDsLogicApi.SetUInt64Config(NativeDsLogicApi.ConfSamplerate, (ulong)sampleRate);
            if (!isDemo)
            {
                NativeDsLogicApi.SetDoubleConfig(NativeDsLogicApi.ConfVth, 1.0);
                var readbackRate = (long)NativeDsLogicApi.GetUInt64Config(NativeDsLogicApi.ConfSamplerate);
                if (readbackRate > 0 && readbackRate != sampleRate)
                {
                    warnings.Add($"Sample rate adjusted by the driver from {SiUnits.FormatFrequency(sampleRate)} to {SiUnits.FormatFrequency(readbackRate)}.");
                    sampleRate = readbackRate;
                }
            }

            for (var ch = 0; ch < 16; ch++)
            {
                NativeDsLogicApi.EnableChannel(ch, ch < channelCount);
            }

            var useRle = false;
            if (request.UseRle && !isDemo && operationMode == "buffer")
            {
                var rleRc = NativeDsLogicApi.SetBoolConfig(NativeDsLogicApi.ConfRle, true);
                var rleReadback = NativeDsLogicApi.GetBoolConfig(NativeDsLogicApi.ConfRle);
                DsViewMcpLog.Write($"RLE enable: rc={rleRc}, readback={rleReadback}.");
                useRle = rleRc == 0 && rleReadback;
                if (!useRle)
                {
                    warnings.Add("RLE compression could not be enabled for the current device or channel mode; the capture was left uncompressed.");
                }
            }

            if (!isDemo && !useRle)
            {
                NativeDsLogicApi.SetBoolConfig(NativeDsLogicApi.ConfRle, false);
            }

            var hardwareDepth = !isDemo && operationMode == "buffer"
                ? (long)NativeDsLogicApi.GetUInt64Config(NativeDsLogicApi.ConfHwDepth)
                : 0;
            var rleDepth = hardwareDepth > 0
                ? (long)Math.Min(hardwareDepth * 1024.0, MaxRleSamples)
                : MaxRleSamples;
            var sampleCap = useRle ? rleDepth : MaxSamples;
            var requestedSamples = sampleRate * Math.Max(0.001, request.DurationMs / 1000.0);
            var durationLimited = false;
            var limit = (long)Math.Round(requestedSamples);
            limit = Math.Clamp(limit, 256, sampleCap);
            if (requestedSamples > sampleCap)
            {
                warnings.Add($"The capture was capped at {sampleCap:N0} samples.");
                durationLimited = true;
            }

            if (!isDemo && operationMode == "buffer" && !useRle && hardwareDepth > 0 && limit > hardwareDepth)
            {
                var depthMs = hardwareDepth * 1000.0 / sampleRate;
                warnings.Add($"Buffer memory holds about {depthMs:0.#} ms at {SiUnits.FormatFrequency(sampleRate)} and {channelCount} channels; the capture was limited to {hardwareDepth:N0} samples. Enable RLE compression or use stream mode for longer windows.");
                limit = hardwareDepth;
                durationLimited = true;
            }

            DsViewMcpLog.Write($"Native capture: device='{device.Model}' mode={operationMode} channels={channelCount} rate={sampleRate} limit={limit}.");
            var limitRc = NativeDsLogicApi.SetUInt64Config(NativeDsLogicApi.ConfLimitSamples, (ulong)limit);
            if (rateRc != 0 || limitRc != 0)
            {
                warnings.Add($"One or more capture settings were adjusted by the driver (rate {rateRc}, limit {limitRc}).");
            }

            var validChannels = (int)NativeDsLogicApi.GetInt16Config(NativeDsLogicApi.ConfValidChannelCount);
            var actualChannelCount = isDemo ? Math.Max(1, validChannels) : channelCount;
            if (!isDemo && validChannels > 0)
            {
                actualChannelCount = Math.Min(channelCount, validChannels);
            }

            if (actualChannelCount <= 0 || actualChannelCount > 16)
            {
                actualChannelCount = channelCount;
            }

            if (!isDemo && actualChannelCount != channelCount)
            {
                warnings.Add($"The device exposes {actualChannelCount} of the {channelCount} requested channels.");
            }

            NativeDsLogicApi.ResetTrigger();
            var accumulator = new CaptureAccumulator(sampleRate, actualChannelCount);
            var callback = new NativeDsLogicApi.DatafeedCallback(accumulator.OnDatafeed);
            _activeCallback = callback;
            var callbackPointer = Marshal.GetFunctionPointerForDelegate(callback);
            NativeDsLogicApi.SetDatafeedCallback(callbackPointer);
            NativeDsLogicApi.SetEventCallback(IntPtr.Zero);

            var started = NativeDsLogicApi.StartCollect();
            if (started != 0)
            {
                throw new DsViewAutomationException("headless-start", $"Could not start the capture (native code {started}, last error {NativeDsLogicApi.LastError()}).");
            }

            var reportedTransitions = 0;
            var lastProgressAt = DateTime.UtcNow;
            void ReportProgress()
            {
                if (CaptureProgress is null)
                {
                    return;
                }

                var total = accumulator.TransitionCount;
                var newCount = total - reportedTransitions;
                var newTransitions = newCount > 0 ? accumulator.GetTransitions(reportedTransitions, newCount) : [];
                reportedTransitions = total;
                try
                {
                    CaptureProgress?.Invoke(this, new NativeCaptureProgress
                    {
                        SampleCount = accumulator.SampleCount,
                        SampleRateHz = sampleRate,
                        ChannelCount = actualChannelCount,
                        NewTransitions = newTransitions,
                    });
                }
                catch
                {
                    // A live-view subscriber must not break the capture.
                }
            }

            var timeout = TimeSpan.FromMilliseconds(Math.Max(request.TimeoutMs, request.DurationMs + 15_000));
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (accumulator.Ended)
                {
                    break;
                }

                if (!NativeDsLogicApi.IsCollecting() && accumulator.PacketCount > 0)
                {
                    Thread.Sleep(100);
                    if (accumulator.Ended || !NativeDsLogicApi.IsCollecting())
                    {
                        break;
                    }
                }

                Thread.Sleep(40);
                var now = DateTime.UtcNow;
                if (now - lastProgressAt >= TimeSpan.FromMilliseconds(80))
                {
                    ReportProgress();
                    lastProgressAt = now;
                }
            }

            if (!accumulator.Ended)
            {
                NativeDsLogicApi.StopCollect();
                Thread.Sleep(300);
                if (!accumulator.Ended)
                {
                    warnings.Add($"The capture did not report completion within {timeout.TotalSeconds:0} s; it was stopped with {accumulator.SampleCount:N0} samples.");
                }
            }

            ReportProgress();

            if (accumulator.CallbackError is { } error)
            {
                throw new DsViewAutomationException("headless-callback", "The headless capture callback failed: " + error);
            }

            if (accumulator.SampleCount == 0)
            {
                throw new DsViewAutomationException("headless-empty",
                    "The headless runtime returned no samples. The analyser may be in use, or the selected mode/rate is not supported.");
            }

            var capture = LogicCapture.FromTransitions(
                sampleRate,
                accumulator.SampleCount,
                actualChannelCount,
                accumulator.Transitions);

            var actualDuration = accumulator.SampleCount * 1000.0 / sampleRate;
            if (!durationLimited && Math.Abs(actualDuration - request.DurationMs) / Math.Max(1, request.DurationMs) > 0.05)
            {
                warnings.Add($"Requested window: {request.DurationMs:0.###} ms; captured {actualDuration:0.###} ms.");
            }

            return new NativeCaptureResult
            {
                Capture = capture,
                SampleRateHz = sampleRate,
                ChannelCount = actualChannelCount,
                Device = device.Model,
                OperationMode = isDemo ? "demo" : operationMode,
                ChannelMode = isDemo ? actualChannelCount : channelCount,
                Rle = useRle,
                Warnings = [.. warnings],
            };
        }
        finally
        {
            try
            {
                if (NativeDsLogicApi.IsCollecting())
                {
                    NativeDsLogicApi.StopCollect();
                    Thread.Sleep(150);
                }

                NativeDsLogicApi.ReleaseDevice();
            }
            catch
            {
                // Releasing the device is best effort.
            }
            finally
            {
                _activeCallback = null;
            }
        }
    }

    private void WaitForDevice(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rc = NativeDsLogicApi.GetInitStatus(out var status);
            if (rc == 0 && status >= 10002)
            {
                return;
            }

            Thread.Sleep(150);
        }

        throw new DsViewAutomationException("headless-init",
            $"The analyser did not finish initializing (last error {NativeDsLogicApi.LastError()}).");
    }

    private static NativeDeviceInfo ChooseDevice(NativeDeviceInfo[] devices, string? requested)
    {
        if (devices.Length == 0)
        {
            throw new DsViewAutomationException("no-device", "No DSLogic or Demo device was found. Check the USB connection and the WinUSB driver.");
        }

        if (!string.IsNullOrWhiteSpace(requested))
        {
            var normalized = Normalize(requested);
            var match = devices.FirstOrDefault(d =>
                Normalize(d.Model).Contains(normalized) || normalized.Contains(Normalize(d.Model)));
            if (match is not null)
            {
                return match;
            }

            throw new DsViewAutomationException("device-not-found",
                $"Device '{requested}' was not found. Available: {string.Join(", ", devices.Select(d => d.Model))}.");
        }

        return devices.FirstOrDefault(d => !d.IsDemo) ?? devices[0];
    }

    private static int ChooseChannelCount(int requested) => Math.Clamp(requested, 1, 16);

    private static int ChannelGroupCount(int channelCount, string operationMode)
    {
        if (operationMode == "stream")
        {
            return channelCount switch
            {
                <= 3 => 3,
                <= 6 => 6,
                <= 12 => 12,
                _ => 16,
            };
        }

        return channelCount switch
        {
            <= 4 => 4,
            <= 8 => 8,
            _ => 16,
        };
    }

    private static short ChannelModeCode(string operationMode, int channelGroupCount)
    {
        if (operationMode == "stream")
        {
            return channelGroupCount switch
            {
                <= 3 => 3,
                <= 6 => 2,
                <= 12 => 1,
                _ => 0,
            };
        }

        return channelGroupCount switch
        {
            <= 4 => 22,
            <= 8 => 21,
            _ => 20,
        };
    }

    private static string Normalize(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public void Shutdown()
    {
        if (!_initialized || _disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            NativeDsLogicApi.ReleaseDevice();
            NativeDsLogicApi.Exit();
        }
        catch
        {
            // The process is exiting.
        }
    }

    public void Dispose() => Shutdown();

    private sealed class CaptureAccumulator
    {
        private readonly object _sync = new();
        private readonly long _sampleRate;
        private readonly int _channelCount;
        private readonly List<Transition> _transitions = [];
        private int _previousMask = -1;
        private long _sampleCount;
        private int _unitsize;
        private bool _ended;
        private byte[] _carry = [];

        public CaptureAccumulator(long sampleRate, int channelCount)
        {
            _sampleRate = sampleRate;
            _channelCount = channelCount;
        }

        public bool Ended
        {
            get { lock (_sync) return _ended; }
        }

        public string? CallbackError { get; private set; }
        public int PacketCount { get; private set; }

        public long SampleCount
        {
            get { lock (_sync) return _sampleCount; }
        }

        public IReadOnlyList<Transition> Transitions
        {
            get { lock (_sync) return [.. _transitions]; }
        }

        public int TransitionCount
        {
            get { lock (_sync) return _transitions.Count; }
        }

        public Transition[] GetTransitions(int start, int count)
        {
            if (count <= 0)
            {
                return [];
            }

            lock (_sync)
            {
                var result = new Transition[count];
                _transitions.CopyTo(start, result, 0, count);
                return result;
            }
        }

        public void OnDatafeed(IntPtr sdi, IntPtr packetPointer)
        {
            try
            {
                var packet = Marshal.PtrToStructure<NativeDsLogicApi.NativeDatafeedPacket>(packetPointer);
                if (packet.Type == NativeDsLogicApi.DatafeedLogicPacket && packet.Payload != IntPtr.Zero)
                {
                    var logic = Marshal.PtrToStructure<NativeDsLogicApi.NativeDatafeedLogic>(packet.Payload);
                    var unitsize = logic.Unitsize > 0 ? logic.Unitsize : (ushort)Math.Max(1, (_channelCount + 7) / 8);
                    var bytes = checked((int)logic.Length);
                    if (bytes <= 0)
                    {
                        return;
                    }

                    var buffer = new byte[bytes];
                    Marshal.Copy(logic.Data, buffer, 0, bytes);
                    lock (_sync)
                    {
                        PacketCount++;
                        _unitsize = unitsize;
                        if (PacketCount == 1)
                        {
                            DsViewMcpLog.Write($"Native logic packet: format={logic.Format}, unitsize={unitsize}, bytes={bytes}, channels={_channelCount}.");
                        }

                        if (logic.Format == 0)
                        {
                            AppendCrossDataPacket(buffer);
                        }
                        else
                        {
                            AppendPackedPacket(buffer, unitsize);
                        }
                    }
                }
                else if (packet.Type == NativeDsLogicApi.DatafeedEnd)
                {
                    lock (_sync)
                    {
                        _ended = true;
                    }
                }
            }
            catch (Exception ex)
            {
                CallbackError = ex.Message;
                lock (_sync)
                {
                    _ended = true;
                }
            }
        }

        private void AppendCrossDataPacket(byte[] buffer)
        {
            var groupBytes = _channelCount * 8;
            if (groupBytes <= 0)
            {
                return;
            }

            var data = JoinCarry(buffer);
            var complete = data.Length - data.Length % groupBytes;
            if (complete > 0)
            {
                LogicDataDecoder.AppendCrossData(
                    data.AsSpan(0, complete),
                    _channelCount,
                    _sampleRate,
                    _transitions,
                    ref _sampleCount,
                    ref _previousMask);
            }

            _carry = complete == data.Length ? [] : data[complete..];
        }

        private void AppendPackedPacket(byte[] buffer, int unitsize)
        {
            if (unitsize <= 0)
            {
                return;
            }

            var data = JoinCarry(buffer);
            var complete = data.Length - data.Length % unitsize;
            if (complete > 0)
            {
                LogicDataDecoder.AppendPacked(
                    data.AsSpan(0, complete),
                    unitsize,
                    _sampleRate,
                    _transitions,
                    ref _sampleCount,
                    ref _previousMask);
            }

            _carry = complete == data.Length ? [] : data[complete..];
        }

        private byte[] JoinCarry(byte[] buffer)
        {
            if (_carry.Length == 0)
            {
                return buffer;
            }

            var data = new byte[_carry.Length + buffer.Length];
            _carry.CopyTo(data, 0);
            buffer.CopyTo(data, _carry.Length);
            return data;
        }
    }
}













