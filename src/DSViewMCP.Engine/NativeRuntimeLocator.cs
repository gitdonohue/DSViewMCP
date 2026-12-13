using System.Diagnostics;

namespace DSViewMCP.Engine;

public sealed class NativeRuntimeLocation
{
    public string? Directory { get; init; }
    public string? RuntimeDll { get; init; }
    public string? ResourceDirectory { get; init; }
    public bool Found => !string.IsNullOrWhiteSpace(Directory) && File.Exists(RuntimeDll);

    public override string ToString() => Found ? Directory! : "(headless runtime not found)";
}

public static class NativeRuntimeLocator
{
    public static NativeRuntimeLocation Find(string? preferredDirectory = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferredDirectory))
        {
            candidates.Add(preferredDirectory);
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DSVIEW_NATIVE_DIR")))
        {
            candidates.Add(Environment.GetEnvironmentVariable("DSVIEW_NATIVE_DIR")!);
        }

        var baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "DsViewNative"));
        candidates.Add(Path.Combine(baseDir, "third_party", "dsview-native"));

        var current = new DirectoryInfo(baseDir);
        for (var i = 0; i < 8 && current is not null; i++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "third_party", "dsview-native"));
            candidates.Add(Path.Combine(current.FullName, "DsViewNative"));
        }

        candidates.AddRange(FindPydsviewInstallations());

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var directory = candidate;
            try
            {
                if (File.Exists(directory))
                {
                    directory = Path.GetDirectoryName(directory) ?? directory;
                }

                directory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"')));
                var dll = Path.Combine(directory, "libsigrok4dsl.dll");
                if (!File.Exists(dll))
                {
                    continue;
                }

                var resources = Path.Combine(directory, "res");
                if (!File.Exists(Path.Combine(resources, "DSLogicPlus.bin")) &&
                    !File.Exists(Path.Combine(resources, "DSLogic.fw")))
                {
                    // Fall back to the firmware resource directory of an installed DSView.
                    var dsview = DsViewLocator.Find();
                    if (dsview.ResourceDirectory is { } installedRes && Directory.Exists(installedRes))
                    {
                        resources = installedRes;
                    }
                }

                return new NativeRuntimeLocation
                {
                    Directory = directory,
                    RuntimeDll = dll,
                    ResourceDirectory = resources,
                };
            }
            catch
            {
                // Try the next candidate.
            }
        }

        return new NativeRuntimeLocation();
    }

    private static IEnumerable<string> FindPydsviewInstallations()
    {
        var roots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Python"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Python"),
        };

        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> candidates;
            try
            {
                candidates = Directory.EnumerateDirectories(root, "pydsview", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var candidate in candidates)
            {
                yield return Path.Combine(candidate, "_libs");
            }
        }
    }
}
