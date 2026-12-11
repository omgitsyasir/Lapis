using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lapis.Launcher.Drivers.P2P.Rpc;

/// <summary>An error object from the sidecar (<c>-32001</c> not compiled, <c>-32002</c> conflict, <c>-32005</c> forbidden...).</summary>
public sealed class P2PRpcException(int code, string message) : Exception(message)
{
    public const int ParseError = -32700;
    public const int InvalidParams = -32602;
    public const int MethodNotFound = -32601;
    public const int NotCompiled = -32001;
    public const int Conflict = -32002;
    public const int Unavailable = -32003;
    public const int AuthFailed = -32004;
    public const int Forbidden = -32005;

    public int Code { get; } = code;
}

/// <summary>A <c>v1.event</c> notification: <c>{seq, time, type, data}</c>.</summary>
public sealed record P2PEvent(long Seq, DateTime Time, string Type, JsonElement Data)
{
    public string? String(string name) => Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public long? Long(string name) => Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
}

/// <summary>Opens the control connection: a Unix socket or a Windows named pipe (address from <c>daemon.started</c>).</summary>
public interface IRpcConnector
{
    Task<Stream> ConnectAsync(string address, CancellationToken cancellationToken);
}

/// <summary>
/// JSON-RPC 2.0, one object per line (NDJSON), as the sidecar's control socket speaks it: requests with ids, and
/// <c>v1.event</c> notifications that may arrive before a subscribe response. Calls fail with
/// <see cref="P2PRpcException"/> for a remote error and <see cref="IOException"/> once the connection is gone.
/// </summary>
public sealed class JsonRpcClient : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private readonly Stream _stream;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _readLoop;
    private long _nextId;
    private int _closed;

    public JsonRpcClient(Stream stream)
    {
        _stream = stream;
        _reader = new StreamReader(stream, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
        _readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>Raised on the read loop for each event; handlers must not block.</summary>
    public event Action<P2PEvent>? EventReceived;

    /// <summary>Raised once when the connection ends (peer closed, read error or dispose).</summary>
    public event Action? Closed;

    public bool IsConnected => Volatile.Read(ref _closed) == 0;

    public Task Completion => _readLoop;

    public async Task<JsonElement> CallAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        if (!IsConnected)
            throw new IOException("The lapis-p2p connection is closed.");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };

        if (parameters != null)
            request["params"] = JsonSerializer.SerializeToNode(parameters, Json);

        try
        {
            await _write.WaitAsync(cancellationToken);

            try
            {
                var bytes = Encoding.UTF8.GetBytes(request.ToJsonString() + "\n");
                await _stream.WriteAsync(bytes, cancellationToken);
                await _stream.FlushAsync(cancellationToken);
            }
            finally
            {
                _write.Release();
            }

            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or P2PRpcException))
        {
            Close(ex);
            throw new IOException("The lapis-p2p connection failed.", ex);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<T?> CallAsync<T>(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var result = await CallAsync(method, parameters, cancellationToken);
        return result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? default : result.Deserialize<T>(Json);
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested && await _reader.ReadLineAsync(_stop.Token) is { } line)
            {
                if (line.Length == 0)
                    continue;

                try
                {
                    Dispatch(line);
                }
                catch (JsonException)
                {
                    // A malformed line is skipped
                }
            }
        }
        catch (Exception)
        {
            // Closed below
        }

        Close(null);
    }

    private void Dispatch(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            return;

        if (root.TryGetProperty("method", out var method) && method.GetString() == "v1.event" && root.TryGetProperty("params", out var p))
        {
            var seq = p.TryGetProperty("seq", out var s) && s.TryGetInt64(out var n) ? n : 0;
            var time = p.TryGetProperty("time", out var t) && t.TryGetDateTime(out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow;
            var type = p.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "";
            var data = p.TryGetProperty("data", out var d) ? d.Clone() : default;
            EventReceived?.Invoke(new P2PEvent(seq, time, type, data));
            return;
        }

        if (!root.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id) || !_pending.TryGetValue(id, out var tcs))
            return;

        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : -32603;
            var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            tcs.TrySetException(new P2PRpcException(code, message));
        }
        else
        {
            tcs.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
        }
    }

    private void Close(Exception? cause)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        foreach (var pending in _pending.Values)
            pending.TrySetException(cause ?? new IOException("The lapis-p2p connection closed."));

        try
        {
            Closed?.Invoke();
        }
        catch (Exception)
        {
            // A handler's failure is its own
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();

        try
        {
            await _stream.DisposeAsync();
        }
        catch (Exception)
        {
            // Already gone
        }

        try
        {
            await _readLoop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // The loop closes itself
        }

        Close(null);
        _stop.Dispose();
    }
}
