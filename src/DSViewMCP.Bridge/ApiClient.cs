using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using DSViewMCP.Contracts;

namespace DSViewMCP.Bridge;

public sealed class ApiException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// A tiny local client for the tray application. The app owns the single hardware connection
/// instance; the bridge is a stdio MCP server that can be launched once per MCP client.
/// </summary>
public sealed class ApiClient : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public ApiClient()
    {
        _pipeName = Environment.GetEnvironmentVariable("DSVIEWMCP_PIPE")?.Trim() is { Length: > 0 } configured
            ? configured
            : "dsview-mcp";
    }

    public async Task<JsonElement?> CallAsync(string method, object? parameters, string? tool, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var request = new ApiRequest
            {
                Method = method,
                Tool = tool,
                Params = parameters is null ? null : JsonSerializer.SerializeToElement(parameters, JsonDefaults.Wire),
            };

            var line = JsonSerializer.Serialize(request, JsonDefaults.Wire);
            try
            {
                await _writer!.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
                var responseLine = await _reader!.ReadLineAsync(cancellationToken).ConfigureAwait(false)
                                   ?? throw new IOException("The DSView MCP background app closed the pipe.");
                var response = JsonSerializer.Deserialize<ApiResponse>(responseLine, JsonDefaults.Wire)
                               ?? throw new IOException("The DSView MCP background app returned an empty response.");
                if (!response.Ok)
                {
                    throw new ApiException(response.Error?.Code ?? "error", response.Error?.Message ?? "Unknown DSView MCP error.");
                }

                return response.Result;
            }
            catch (IOException ex)
            {
                CloseConnection();
                throw new ApiException("app-disconnected", $"Lost the connection to the DSView MCP background app. {ex.Message}");
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_pipe is { IsConnected: true } && _reader is not null && _writer is not null)
        {
            return;
        }

        CloseConnection();
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(300, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            pipe.Dispose();
            await StartAppAsync(cancellationToken).ConfigureAwait(false);
            pipe = await ConnectWithRetryAsync(cancellationToken).ConfigureAwait(false);
        }

        _pipe = pipe;
        _reader = new StreamReader(pipe, new System.Text.UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        _writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        // Say hello so the activity log can show which client process is attached.
        var hello = new HelloRequest
        {
            Client = "bridge",
            ProcessId = Environment.ProcessId,
            Version = typeof(ApiClient).Assembly.GetName().Version?.ToString(3) ?? "",
        };
        var helloLine = JsonSerializer.Serialize(new ApiRequest
        {
            Method = ApiMethods.Hello,
            Tool = "hello",
            Params = JsonSerializer.SerializeToElement(hello, JsonDefaults.Wire),
        }, JsonDefaults.Wire);
        await _writer.WriteLineAsync(helloLine.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task StartAppAsync(CancellationToken cancellationToken)
    {
        var app = FindAppPath();
        if (app is null)
        {
            throw new ApiException("app-not-running",
                "The DSView MCP background app is not running and its executable could not be found next to the bridge. " +
                "Start DsViewMCP.App.exe, or set DSVIEWMCP_APP_PATH to its full path.");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = app,
                Arguments = "--background",
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(app) ?? AppContext.BaseDirectory,
            });
        }
        catch (Exception ex)
        {
            throw new ApiException("app-start-failed", $"Could not start the DSView MCP background app: {ex.Message}");
        }

        // WinUI needs a moment to show its (hidden) window and start the pipe host.
        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
    }

    private async Task<NamedPipeClientStream> ConnectWithRetryAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(500, cancellationToken).ConfigureAwait(false);
                return pipe;
            }
            catch (Exception ex)
            {
                last = ex;
                pipe.Dispose();
                await Task.Delay(350, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new ApiException("app-start-timeout",
            $"The DSView MCP background app did not open the '{_pipeName}' pipe within 45 seconds. {last?.Message}");
    }

    private static string? FindAppPath()
    {
        var env = Environment.GetEnvironmentVariable("DSVIEWMCP_APP_PATH");
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(env))
        {
            candidates.Add(env);
        }

        var baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "DsViewMCP.App.exe"));
        candidates.Add(Path.Combine(baseDir, "..", "DsViewMCP.App", "DsViewMCP.App.exe"));
        candidates.Add(Path.Combine(baseDir, "..", "..", "..", "..", "DsViewMCP.App", "DsViewMCP.App.exe"));

        // Development layout: find the WinUI app output under src/DSViewMCP.App/bin.
        var current = new DirectoryInfo(baseDir);
        for (var i = 0; i < 8 && current is not null; i++, current = current.Parent)
        {
            var projects = new List<string>
            {
                Path.Combine(current.FullName, "src", "DSViewMCP.App"),
                Path.Combine(current.FullName, "DSViewMCP.App"),
            };

            if (current.Parent is not null)
            {
                projects.Add(Path.Combine(current.Parent.FullName, "src", "DSViewMCP.App"));
            }

            foreach (var appProject in projects.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(appProject))
                {
                    continue;
                }

                try
                {
                    candidates.AddRange(Directory.EnumerateFiles(appProject, "DsViewMCP.App.exe", SearchOption.AllDirectories));
                }
                catch
                {
                    // Ignore enumeration problems in development layouts.
                }
            }
        }

        return candidates
            .Select(c =>
            {
                try
                {
                    return Path.GetFullPath(c);
                }
                catch
                {
                    return c;
                }
            })
            .FirstOrDefault(File.Exists);
    }

    private void CloseConnection()
    {
        try
        {
            _reader?.Dispose();
            _writer?.Dispose();
            _pipe?.Dispose();
        }
        catch
        {
            // Already closed.
        }

        _reader = null;
        _writer = null;
        _pipe = null;
    }

    public ValueTask DisposeAsync()
    {
        CloseConnection();
        _lock.Dispose();
        return ValueTask.CompletedTask;
    }
}


