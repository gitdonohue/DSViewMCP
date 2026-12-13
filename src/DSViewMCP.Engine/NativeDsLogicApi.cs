using System.Runtime.InteropServices;

namespace DSViewMCP.Engine;

/// <summary>
/// Direct bindings to the DSView libsigrok4DSL runtime. This is the headless capture
/// path: no DSView window, no UI Automation, and no foreground flashing.
/// The runtime folder is supplied by <see cref="NativeRuntimeLocator"/>.
/// </summary>
public sealed class NativeDsLogicApi
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetStringFn(string value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetListFn(out IntPtr list, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeviceFn(ulong handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OutIntFn(out int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetConfigFn(IntPtr ch, IntPtr cg, int key, out IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetConfigFn(IntPtr ch, IntPtr cg, int key, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnableFn(int index, int enable);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetCallbackFn(IntPtr cb);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr NewUInt64Fn(ulong value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr NewInt16Fn(short value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr NewDoubleFn(double value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr NewBooleanFn(int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong GetUInt64Fn(IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate short GetInt16Fn(IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetBooleanFn(IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UnrefFn(IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeFn(IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetStringFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ShortFn(ushort value);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    private static readonly object LoadGate = new();
    private static bool _loaded;

    private static SetStringFn? _setFirmwareDir;
    private static IntFn? _libInit;
    private static IntFn? _libExit;
    private static GetListFn? _getDeviceList;
    private static DeviceFn? _activeDevice;
    private static IntFn? _releaseDevice;
    private static OutIntFn? _getInitStatus;
    private static IntFn? _getLastError;
    private static GetConfigFn? _getConfig;
    private static SetConfigFn? _setConfig;
    private static EnableFn? _enableChannel;
    private static SetCallbackFn? _setDatafeedCallback;
    private static SetCallbackFn? _setEventCallback;
    private static IntFn? _startCollect;
    private static IntFn? _stopCollect;
    private static IntFn? _isCollecting;
    private static NewUInt64Fn? _newUInt64;
    private static NewInt16Fn? _newInt16;
    private static NewDoubleFn? _newDouble;
    private static NewBooleanFn? _newBoolean;
    private static GetUInt64Fn? _getUInt64;
    private static GetInt16Fn? _getInt16;
    private static GetBooleanFn? _getBoolean;
    private static UnrefFn? _unref;
    private static FreeFn? _gFree;
    private static GetStringFn? _getVersion;
    private static IntFn? _triggerReset;
    private static ShortFn? _triggerSetEnabled;

    public const int ConfSamplerate = 30000;
    public const int ConfOperationMode = 30065;
    public const int ConfBufferOptions = 30066;
    public const int ConfChannelMode = 30067;
    public const int ConfLimitSamples = 50001;
    public const int ConfValidChannelCount = 30027;
    public const int ConfTotalChannelCount = 30026;
    public const int ConfHwDepth = 30075;
    public const int ConfRle = 30008;
    public const int ConfVth = 30072;

    public static bool IsLoaded => _loaded;

    public static void Load(string runtimeDirectory)
    {
        lock (LoadGate)
        {
            if (_loaded)
            {
                return;
            }

            var directory = Path.GetFullPath(runtimeDirectory);
            var runtimePath = Path.Combine(directory, "libsigrok4dsl.dll");
            var glibPath = Path.Combine(directory, "libglib-2.0-0.dll");
            if (!File.Exists(runtimePath))
            {
                throw new FileNotFoundException("libsigrok4dsl.dll was not found.", runtimePath);
            }

            if (!File.Exists(glibPath))
            {
                throw new FileNotFoundException("libglib-2.0-0.dll was not found.", glibPath);
            }

            // Dependencies (libusb, zlib, libwinpthread, libgcc) live beside the runtime.
            _ = SetDllDirectory(directory);
            Environment.SetEnvironmentVariable("PATH", directory + ";" + Environment.GetEnvironmentVariable("PATH"));

            var runtime = NativeLibrary.Load(runtimePath);
            var glib = NativeLibrary.Load(glibPath);

            T Fn<T>(IntPtr library, string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

            _setFirmwareDir = Fn<SetStringFn>(runtime, "ds_set_firmware_resource_dir");
            _libInit = Fn<IntFn>(runtime, "ds_lib_init");
            _libExit = Fn<IntFn>(runtime, "ds_lib_exit");
            _getDeviceList = Fn<GetListFn>(runtime, "ds_get_device_list");
            _activeDevice = Fn<DeviceFn>(runtime, "ds_active_device");
            _releaseDevice = Fn<IntFn>(runtime, "ds_release_actived_device");
            _getInitStatus = Fn<OutIntFn>(runtime, "ds_get_actived_device_init_status");
            _getLastError = Fn<IntFn>(runtime, "ds_get_last_error");
            _getConfig = Fn<GetConfigFn>(runtime, "ds_get_actived_device_config");
            _setConfig = Fn<SetConfigFn>(runtime, "ds_set_actived_device_config");
            _enableChannel = Fn<EnableFn>(runtime, "ds_enable_device_channel_index");
            _setDatafeedCallback = Fn<SetCallbackFn>(runtime, "ds_set_datafeed_callback");
            _setEventCallback = Fn<SetCallbackFn>(runtime, "ds_set_event_callback");
            _startCollect = Fn<IntFn>(runtime, "ds_start_collect");
            _stopCollect = Fn<IntFn>(runtime, "ds_stop_collect");
            _isCollecting = Fn<IntFn>(runtime, "ds_is_collecting");
            _newUInt64 = Fn<NewUInt64Fn>(glib, "g_variant_new_uint64");
            _newInt16 = Fn<NewInt16Fn>(glib, "g_variant_new_int16");
            _newDouble = Fn<NewDoubleFn>(glib, "g_variant_new_double");
            _newBoolean = Fn<NewBooleanFn>(glib, "g_variant_new_boolean");
            _getUInt64 = Fn<GetUInt64Fn>(glib, "g_variant_get_uint64");
            _getInt16 = Fn<GetInt16Fn>(glib, "g_variant_get_int16");
            _getBoolean = Fn<GetBooleanFn>(glib, "g_variant_get_boolean");
            _unref = Fn<UnrefFn>(glib, "g_variant_unref");
            _gFree = Fn<FreeFn>(glib, "g_free");
            _getVersion = Fn<GetStringFn>(runtime, "sr_get_lib_version_string");
            _triggerReset = Fn<IntFn>(runtime, "ds_trigger_reset");
            _triggerSetEnabled = Fn<ShortFn>(runtime, "ds_trigger_set_en");
            _loaded = true;
        }
    }

    public static void SetFirmwareDirectory(string directory) => _setFirmwareDir!(directory);

    public static int Init() => _libInit!();

    public static int Exit() => _libExit!();

    public static string? Version()
    {
        try
        {
            var pointer = _getVersion!();
            return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
        }
        catch
        {
            return null;
        }
    }

    public static NativeDeviceInfo[] GetDevices()
    {
        var rc = _getDeviceList!(out var list, out var count);
        if (rc != 0 || list == IntPtr.Zero || count <= 0)
        {
            return [];
        }

        try
        {
            var size = Marshal.SizeOf<NativeDeviceBaseInfo>();
            var result = new NativeDeviceInfo[count];
            for (var i = 0; i < count; i++)
            {
                var raw = Marshal.PtrToStructure<NativeDeviceBaseInfo>(list + i * size);
                var name = System.Text.Encoding.UTF8.GetString(raw.Name).TrimEnd('\0');
                result[i] = new NativeDeviceInfo
                {
                    Handle = raw.Handle,
                    NativeName = name,
                    Model = name.Contains("Demo", StringComparison.OrdinalIgnoreCase)
                        ? "Demo Device"
                        : name.Replace("PLus", "Plus", StringComparison.OrdinalIgnoreCase),
                };
            }

            return result;
        }
        finally
        {
            _gFree!(list);
        }
    }

    public static int ActiveDevice(ulong handle) => _activeDevice!(handle);

    public static int ReleaseDevice() => _releaseDevice!();

    public static int LastError() => _getLastError!();

    public static int GetInitStatus(out int status) => _getInitStatus!(out status);

    public static int SetInt16Config(int key, short value) =>
        _setConfig!(IntPtr.Zero, IntPtr.Zero, key, _newInt16!(value));

    public static int SetUInt64Config(int key, ulong value) =>
        _setConfig!(IntPtr.Zero, IntPtr.Zero, key, _newUInt64!(value));

    public static int SetStopOption(short value) => SetInt16Config(ConfBufferOptions, value);

    public static int SetDoubleConfig(int key, double value) =>
        _setConfig!(IntPtr.Zero, IntPtr.Zero, key, _newDouble!(value));

    public static int SetBoolConfig(int key, bool value) =>
        _setConfig!(IntPtr.Zero, IntPtr.Zero, key, _newBoolean!(value ? 1 : 0));

    public static bool GetBoolConfig(int key)
    {
        var rc = _getConfig!(IntPtr.Zero, IntPtr.Zero, key, out var data);
        if (rc != 0 || data == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return _getBoolean!(data) != 0;
        }
        finally
        {
            _unref!(data);
        }
    }

    public static short GetInt16Config(int key)
    {
        var rc = _getConfig!(IntPtr.Zero, IntPtr.Zero, key, out var data);
        if (rc != 0 || data == IntPtr.Zero)
        {
            return -1;
        }

        try
        {
            return _getInt16!(data);
        }
        finally
        {
            _unref!(data);
        }
    }

    public static ulong GetUInt64Config(int key)
    {
        var rc = _getConfig!(IntPtr.Zero, IntPtr.Zero, key, out var data);
        if (rc != 0 || data == IntPtr.Zero)
        {
            return 0;
        }

        try
        {
            return _getUInt64!(data);
        }
        finally
        {
            _unref!(data);
        }
    }

    public static void EnableChannel(int index, bool enabled) => _enableChannel!(index, enabled ? 1 : 0);

    public static void ResetTrigger() { try { _triggerReset?.Invoke(); _triggerSetEnabled?.Invoke(0); } catch { } }


    public static void SetDatafeedCallback(IntPtr callback) => _setDatafeedCallback!(callback);

    public static void SetEventCallback(IntPtr callback) => _setEventCallback!(callback);

    public static int StartCollect() => _startCollect!();

    public static int StopCollect() => _stopCollect!();

    public static bool IsCollecting() => _isCollecting!() != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeDeviceBaseInfo
    {
        public ulong Handle;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 150)]
        public byte[] Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeDatafeedPacket
    {
        public ushort Type;
        public ushort Status;
        public IntPtr Payload;
        public int ExportOriginalData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeDatafeedLogic
    {
        public ulong Length;
        public int Format;
        public ushort Index;
        public ushort Order;
        public ushort Unitsize;
        public ushort DataError;
        public ulong ErrorPattern;
        public IntPtr Data;
    }


    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void DatafeedCallback(IntPtr sdi, IntPtr packet);

    public const ushort DatafeedEnd = 10001;
    public const ushort DatafeedLogicPacket = 10004;
}

public sealed class NativeDeviceInfo
{
    public required ulong Handle { get; init; }
    public required string NativeName { get; init; }
    public required string Model { get; init; }
    public bool IsDemo => Model.Contains("Demo", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Model;
}









