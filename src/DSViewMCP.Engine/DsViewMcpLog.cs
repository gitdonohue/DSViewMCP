namespace DSViewMCP.Engine;

/// <summary>
/// Small rotating file log shared by the tray app, the engine and the API host. Keeping this
/// dependency-free makes it usable during startup before any UI services exist.
/// </summary>
public static class DsViewMcpLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 2 * 1024 * 1024;

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSViewMCP", "logs");

    public static string FilePath { get; } = Path.Combine(Directory, "dsviewmcp.log");

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                {
                    var old = Path.Combine(Directory, "dsviewmcp.old.log");
                    File.Move(FilePath, old, overwrite: true);
                }

                System.IO.File.AppendAllText(FilePath,
                    $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }
}
