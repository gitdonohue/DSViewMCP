using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using DSViewMCP.Contracts;

namespace DSViewMCP.Engine;

public sealed record ApiActivity(
    DateTimeOffset At,
    string Kind,
    string Message,
    string? Tool = null,
    long? DurationMs = null,
    bool? Ok = null);

public sealed class NamedPipeApiServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly DsViewController _controller;
    private readonly ApiDispatcher _dispatcher;
    private readonly CancellationTokenSource _cts = new();
    private readonly HashSet<int> _clients = [];
    private readonly object _clientLock = new();
    private Task? _acceptLoop;
    private int _nextClientId;

    public NamedPipeApiServer(string pipeName, DsViewController controller)
    {
        _pipeName = pipeName;
        _controller = controller;
        _dispatcher = new ApiDispatcher(controller);
    }

    public string PipeName => _pipeName;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    public int ActiveClients
    {
        get
        {
            lock (_clientLock)
            {
                return _clients.Count;
            }
        }
    }

    public event EventHandler<ApiActivity>? Activity;

    public void Start()
    {
        if (_acceptLoop is not null)
        {
            return;
        }

        _acceptLoop = Task.Run(AcceptLoopAsync);
        DsViewMcpLog.Write($"API server starting on pipe '{_pipeName}'.");
        Report(new ApiActivity(DateTimeOffset.Now, "server", $"MCP API listening on pipe '{_pipeName}'."));
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var connectedPipe = pipe;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(connectedPipe, _cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        DsViewMcpLog.Write("Unhandled API client error: " + ex);
                        connectedPipe.Dispose();
                    }
                }, CancellationToken.None);
                pipe = null;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                DsViewMcpLog.Write("API listener error: " + ex);
                Report(new ApiActivity(DateTimeOffset.Now, "error", $"API listener error: {ex.Message}", Ok: false));
                await Task.Delay(500).ConfigureAwait(false);
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken serverToken)
    {
        var clientId = Interlocked.Increment(ref _nextClientId);
        lock (_clientLock)
        {
            _clients.Add(clientId);
        }

        _controller.ServerState = (ActiveClients, StartedAt, _pipeName);
        DsViewMcpLog.Write($"Client {clientId} connected.");
        Report(new ApiActivity(DateTimeOffset.Now, "client", $"MCP bridge connected (client {clientId})."));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(serverToken);

        try
        {
            using var reader = new StreamReader(pipe, new System.Text.UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

            while (!linked.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(linked.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                ApiResponse response;
                ApiRequest? request = null;
                var started = Stopwatch.StartNew();
                try
                {
                    request = JsonSerializer.Deserialize<ApiRequest>(line, JsonDefaults.Wire);
                    if (request is null)
                    {
                        throw new JsonException("Empty request.");
                    }

                    DsViewMcpLog.Write($"API request {request.Method} tool={request.Tool ?? "-"}.");
                    response = await _dispatcher.HandleAsync(request, linked.Token).ConfigureAwait(false);
                    DsViewMcpLog.Write($"API response {request.Method} ok={response.Ok} in {started.ElapsedMilliseconds} ms" + (response.Ok ? "." : $": {response.Error?.Message}"));
                }
                catch (OperationCanceledException) when (linked.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    response = ApiResponse.Failure("internal", ex.Message);
                    DsViewMcpLog.Write($"API request {request?.Method ?? "?"} threw: {ex}");
                }

                started.Stop();
                var tool = request?.Tool ?? request?.Method ?? "request";
                Report(new ApiActivity(
                    DateTimeOffset.Now,
                    "tool",
                    response.Ok ? tool : $"{tool}: {response.Error?.Message}",
                    tool,
                    started.ElapsedMilliseconds,
                    response.Ok));

                var json = JsonSerializer.Serialize(response, JsonDefaults.Wire);
                await writer.WriteLineAsync(json.AsMemory(), linked.Token).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // The client went away.
        }
        catch (OperationCanceledException)
        {
            // Server stopping.
        }
        catch (Exception ex)
        {
            DsViewMcpLog.Write($"Client {clientId} failed: {ex}");
            Report(new ApiActivity(DateTimeOffset.Now, "error", $"Client {clientId} failed: {ex.Message}", Ok: false));
        }
        finally
        {
            lock (_clientLock)
            {
                _clients.Remove(clientId);
            }

            _controller.ServerState = (ActiveClients, StartedAt, _pipeName);
            DsViewMcpLog.Write($"Client {clientId} disconnected.");
            Report(new ApiActivity(DateTimeOffset.Now, "client", $"MCP bridge disconnected (client {clientId})."));
            pipe.Dispose();
        }
    }

    private void Report(ApiActivity activity) => Activity?.Invoke(this, activity);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch
            {
                // Shutting down.
            }
        }

        _cts.Dispose();
    }
}

public sealed class ApiDispatcher
{
    private readonly DsViewController _controller;

    public ApiDispatcher(DsViewController controller)
    {
        _controller = controller;
    }

    public async Task<ApiResponse> HandleAsync(ApiRequest request, CancellationToken cancellationToken)
    {
        try
        {
            object? result = request.Method switch
            {
                ApiMethods.Ping => new { pong = true, at = DateTimeOffset.Now },
                ApiMethods.Hello => HandleHello(request),
                ApiMethods.Status => await _controller.BuildServerStatusAsync(cancellationToken).ConfigureAwait(false),
                ApiMethods.ListDevices => await _controller.GetDevicesAsync(cancellationToken).ConfigureAwait(false),
                ApiMethods.GetConfiguration => await _controller.GetConfigurationAsync(cancellationToken).ConfigureAwait(false),
                ApiMethods.Configure => await _controller.ConfigureAsync(
                    Deserialize<ConfigureRequest>(request) ?? new ConfigureRequest(), cancellationToken).ConfigureAwait(false),
                ApiMethods.RunCapture => await HandleCaptureAsync(
                    Deserialize<CaptureRequest>(request) ?? new CaptureRequest(), cancellationToken).ConfigureAwait(false),
                ApiMethods.ListCaptures => HandleListCaptures(request),
                ApiMethods.GetCapture => HandleGetCapture(request),
                ApiMethods.AnalyzeCapture => await Task.Run(
                    () => _controller.Analyze(Required<AnalyzeRequest>(request)), cancellationToken).ConfigureAwait(false),
                ApiMethods.ExportCapture => await Task.Run(
                    () => _controller.Export(Required<ExportRequest>(request)), cancellationToken).ConfigureAwait(false),
                ApiMethods.DeleteCapture => HandleDelete(request),
                ApiMethods.ListDecoders => _controller.GetDecoders(),
                ApiMethods.DecodeUart => await Task.Run(
                    () => _controller.DecodeUart(Required<UartDecodeRequest>(request)), cancellationToken).ConfigureAwait(false),
                ApiMethods.DecodeSpi => await Task.Run(
                    () => _controller.DecodeSpi(Required<SpiDecodeRequest>(request)), cancellationToken).ConfigureAwait(false),
                ApiMethods.DecodeI2c => await Task.Run(
                    () => _controller.DecodeI2c(Required<I2cDecodeRequest>(request)), cancellationToken).ConfigureAwait(false),
                ApiMethods.ShowDsView => await HandleShowAsync(cancellationToken).ConfigureAwait(false),
                ApiMethods.CancelOperation => HandleCancel(),
                _ => throw new NotSupportedException($"Unknown API method '{request.Method}'."),
            };

            return ApiResponse.Success(result, JsonDefaults.Wire);
        }
        catch (DsViewAutomationException ex)
        {
            return ApiResponse.Failure(ex.Code, ex.Message);
        }
        catch (CaptureFormatException ex)
        {
            return ApiResponse.Failure("format", ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return ApiResponse.Failure("not-found", ex.Message);
        }
        catch (OperationCanceledException)
        {
            return ApiResponse.Failure("cancelled", "The operation was cancelled.");
        }
        catch (Exception ex)
        {
            return ApiResponse.Failure("internal", ex.Message, ex.ToString());
        }
    }

    private object HandleHello(ApiRequest request)
    {
        _ = Deserialize<HelloRequest>(request);
        _controller.ServerState = (_controller.ServerState.ActiveClients, _controller.ServerState.StartedAt, _controller.ServerState.PipeName);
        return new HelloResult
        {
            AppVersion = typeof(DsViewController).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            PipeName = _controller.ServerState.PipeName,
            ActiveClients = _controller.ServerState.ActiveClients,
            EngineReady = _controller.EngineReady,
        };
    }
    private async Task<object> HandleCaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
    {
        var record = await _controller.CaptureAsync(request, cancellationToken).ConfigureAwait(false);
        // Keep the wire result to the public summary; LogicCapture is an internal analysis model.
        return record.Summary;
    }

    private object HandleListCaptures(ApiRequest request)
    {
        var limit = 50;
        if (request.Params is { ValueKind: JsonValueKind.Object } parameters &&
            parameters.TryGetProperty("limit", out var limitElement) &&
            limitElement.TryGetInt32(out var parsed))
        {
            limit = Math.Clamp(parsed, 1, 500);
        }

        var captures = _controller.ListCaptures(limit);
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
                SampleRateLabel = c.SampleRateLabel,
                DurationMs = c.DurationMs,
                EdgeCount = c.EdgeCount,
                TransitionCount = c.TransitionCount,
                WarningCount = c.Warnings.Length,
                HasVcd = !string.IsNullOrWhiteSpace(c.VcdPath),
            }).ToArray(),
            Total = captures.Count,
            CaptureDirectory = _controller.CaptureDirectory,
        };
    }

    private object HandleGetCapture(ApiRequest request)
    {
        var get = Required<GetCaptureRequest>(request);
        if (string.IsNullOrWhiteSpace(get.CaptureId))
        {
            throw new CaptureFormatException("captureId is required.");
        }

        return _controller.GetCapture(get.CaptureId, get.PreviewPoints);
    }

    private object HandleDelete(ApiRequest request)
    {
        var delete = Required<DeleteCaptureRequest>(request);
        _controller.DeleteCapture(delete.CaptureId);
        return new { deleted = true, captureId = delete.CaptureId };
    }

    private async Task<object?> HandleShowAsync(CancellationToken cancellationToken)
    {
        await _controller.ShowDsViewAsync(cancellationToken).ConfigureAwait(false);
        return new { shown = true };
    }

    private object HandleCancel()
    {
        _controller.CancelCurrent();
        return new { cancelled = true };
    }

    private static T Required<T>(ApiRequest request) where T : class =>
        Deserialize<T>(request) ?? throw new CaptureFormatException($"Parameters for '{request.Method}' are required.");

    private static T? Deserialize<T>(ApiRequest request) where T : class
    {
        if (request.Params is not { } element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return element.Deserialize<T>(JsonDefaults.Wire);
    }
}





