using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSViewMCP.Contracts;

/// <summary>
/// Named-pipe API spoken between the stdio MCP bridge and the tray application.
/// One request/response pair per line, UTF-8 JSON.
/// </summary>
public static class ApiMethods
{
    public const string Hello = "hello";
    public const string Ping = "ping";
    public const string Status = "status";
    public const string ListDevices = "devices.list";
    public const string GetConfiguration = "config.get";
    public const string Configure = "config.set";
    public const string RunCapture = "capture.run";
    public const string ListCaptures = "captures.list";
    public const string GetCapture = "captures.get";
    public const string AnalyzeCapture = "captures.analyze";
    public const string ExportCapture = "captures.export";
    public const string DeleteCapture = "captures.delete";
    public const string ListDecoders = "decoders.list";
    public const string DecodeUart = "decode.uart";
    public const string DecodeSpi = "decode.spi";
    public const string DecodeI2c = "decode.i2c";
    public const string ShowDsView = "dsview.show";
    public const string CancelOperation = "operation.cancel";
}

public sealed class ApiRequest
{
    public string Method { get; set; } = "";
    /// <summary>MCP tool name; used by the app's activity log.</summary>
    public string? Tool { get; set; }
    public JsonElement? Params { get; set; }
}

public sealed class ApiResponse
{
    public bool Ok { get; set; }
    public JsonElement? Result { get; set; }
    public ApiError? Error { get; set; }

    public static ApiResponse Success(object? result, JsonSerializerOptions options) => new()
    {
        Ok = true,
        Result = result is null ? null : JsonSerializer.SerializeToElement(result, result.GetType(), options),
    };

    public static ApiResponse Failure(string code, string message, string? detail = null) => new()
    {
        Ok = false,
        Error = new ApiError { Code = code, Message = message, Detail = detail },
    };
}

public sealed class ApiError
{
    public string Code { get; set; } = "error";
    public string Message { get; set; } = "";
    public string? Detail { get; set; }
}

public sealed class HelloRequest
{
    public string Client { get; set; } = "bridge";
    public int ProcessId { get; set; }
    public string Version { get; set; } = "";
}

public sealed class HelloResult
{
    public string AppVersion { get; set; } = "";
    public string PipeName { get; set; } = "";
    public int ActiveClients { get; set; }
    public bool EngineReady { get; set; }
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static readonly JsonSerializerOptions Pretty = new(Wire)
    {
        WriteIndented = true,
    };
}

