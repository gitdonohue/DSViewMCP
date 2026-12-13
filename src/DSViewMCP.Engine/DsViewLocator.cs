using System.Diagnostics;
using Microsoft.Win32;

namespace DSViewMCP.Engine;

public sealed class DsViewInstallation
{
    public string? ExecutablePath { get; init; }
    public string? InstallDirectory { get; init; }
    public string? DecoderDirectory { get; init; }
    public string? ResourceDirectory { get; init; }
    public string? FileVersion { get; init; }
    public bool IsInstalled => !string.IsNullOrWhiteSpace(ExecutablePath) && File.Exists(ExecutablePath);
}

public static class DsViewLocator
{
    public static DsViewInstallation Find(string? preferredPath = null)
    {
        var candidates = new List<string>();
        foreach (var value in new[]
                 {
                     preferredPath,
                     Environment.GetEnvironmentVariable("DSVIEW_PATH"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DSView", "DSView.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "DSView", "DSView.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DSView", "DSView.exe"),
                 })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                candidates.Add(value);
            }
        }

        candidates.AddRange(FindFromUninstallRegistry());
        candidates.AddRange(FindOnPath("DSView.exe"));

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"')));
                if (!File.Exists(full))
                {
                    continue;
                }

                var dir = Path.GetDirectoryName(full);
                var version = FileVersionInfo.GetVersionInfo(full).FileVersion;
                return new DsViewInstallation
                {
                    ExecutablePath = full,
                    InstallDirectory = dir,
                    DecoderDirectory = dir is null ? null : Path.Combine(dir, "decoders"),
                    ResourceDirectory = dir is null ? null : Path.Combine(dir, "res"),
                    FileVersion = string.IsNullOrWhiteSpace(version) ? null : version,
                };
            }
            catch
            {
                // Ignore malformed candidates.
            }
        }

        return new DsViewInstallation();
    }

    private static IEnumerable<string> FindFromUninstallRegistry()
    {
        var found = new List<string>();
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            string[] keys =
            [
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            ];

            foreach (var keyPath in keys)
            {
                try
                {
                    using var root = hive.OpenSubKey(keyPath);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var sub = root.OpenSubKey(name);
                        var display = sub?.GetValue("DisplayName") as string;
                        if (display is null || !display.Contains("DSView", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var install = sub?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(install))
                        {
                            found.Add(Path.Combine(install, "DSView.exe"));
                        }

                        var uninstall = sub?.GetValue("UninstallString") as string;
                        if (!string.IsNullOrWhiteSpace(uninstall))
                        {
                            var exe = uninstall.Trim('"').Split('"')[0];
                            var dir = Path.GetDirectoryName(exe);
                            if (dir is not null)
                            {
                                found.Add(Path.Combine(dir, "DSView.exe"));
                            }
                        }
                    }
                }
                catch
                {
                    // Registry access may be denied; keep looking.
                }
            }
        }

        return found;
    }
    private static IEnumerable<string> FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            yield break;
        }

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(dir.Trim().Trim('"'), executable);
            }
            catch
            {
                continue;
            }

            yield return candidate;
        }
    }
}

