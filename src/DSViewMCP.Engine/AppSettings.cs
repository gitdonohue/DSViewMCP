using System.Text.Json;
using Microsoft.Win32;

namespace DSViewMCP.Engine;

public sealed class AppSettings
{
    public const int DefaultMcpHttpPort = 5588;

    public string? DsViewPath { get; set; }
    public string? NativeRuntimeDirectory { get; set; }
    public string CaptureDirectory { get; set; } = "";
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public int McpHttpPort { get; set; } = DefaultMcpHttpPort;
    public long DefaultSampleRateHz { get; set; } = 50_000_000;
    public double DefaultDurationMs { get; set; } = 1000;
    public int DefaultChannelMode { get; set; } = 6;
    public string DefaultOperationMode { get; set; } = "buffer";
    public bool DefaultRle { get; set; } = true;
    public bool PreferCompressedExport { get; set; } = true;
    public bool ShowTrayNotificationOnClose { get; set; } = true;
}

public static class AppPaths
{
    public static string BaseDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSViewMCP");

    public static string SettingsFile { get; } = Path.Combine(BaseDirectory, "settings.json");
    public static string StagingDirectory { get; } = Path.Combine(BaseDirectory, "staging");
    public static string LogDirectory { get; } = Path.Combine(BaseDirectory, "logs");

    public static string DefaultCaptureDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DSViewMCP", "Captures");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(StagingDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}

public sealed class SettingsStore
{
    private readonly object _gate = new();
    private AppSettings _current;

    public SettingsStore()
    {
        AppPaths.EnsureCreated();
        _current = Load();
        EnsureCaptureDirectory();
    }

    public AppSettings Current => _current;

    public event EventHandler? Changed;

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            settings.CaptureDirectory = string.IsNullOrWhiteSpace(settings.CaptureDirectory)
                ? AppPaths.DefaultCaptureDirectory
                : Environment.ExpandEnvironmentVariables(settings.CaptureDirectory);

            Directory.CreateDirectory(settings.CaptureDirectory);
            ApplyStartupSetting(settings.StartWithWindows);
            AtomicWrite(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonDefaults.Pretty));
            _current = settings;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Update(Action<AppSettings> mutate)
    {
        AppSettings clone;
        lock (_gate)
        {
            clone = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_current, JsonDefaults.Wire), JsonDefaults.Wire) ?? new AppSettings();
        }

        mutate(clone);
        Save(clone);
    }

    public static void ApplyStartupSetting(bool enabled)
    {
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string valueName = "DSViewMCP";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(runKey);
            if (key is null)
            {
                return;
            }

            if (!enabled)
            {
                key.DeleteValue(valueName, throwOnMissingValue: false);
                return;
            }

            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) && exe.EndsWith("DsViewMCP.App.exe", StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(valueName, $"\"{exe}\" --background", RegistryValueKind.String);
            }
        }
        catch
        {
            // The setting is a convenience; a locked-down registry is not a fatal error.
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonDefaults.Wire);
                if (settings is not null)
                {
                    if (string.IsNullOrWhiteSpace(settings.CaptureDirectory))
                    {
                        settings.CaptureDirectory = AppPaths.DefaultCaptureDirectory;
                    }

                    if (settings.McpHttpPort is <= 0 or > 65535)
                    {
                        settings.McpHttpPort = AppSettings.DefaultMcpHttpPort;
                    }

                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to defaults below; a corrupt settings file should never prevent startup.
        }

        return new AppSettings { CaptureDirectory = AppPaths.DefaultCaptureDirectory };
    }

    private void EnsureCaptureDirectory()
    {
        try
        {
            Directory.CreateDirectory(_current.CaptureDirectory);
        }
        catch
        {
            _current.CaptureDirectory = Path.Combine(AppPaths.BaseDirectory, "captures");
            Directory.CreateDirectory(_current.CaptureDirectory);
        }
    }

    private static void AtomicWrite(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}



