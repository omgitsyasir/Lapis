using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lapis.Launcher.Drivers.P2P;
using Lapis.Launcher.Drivers.P2P.Rpc;

namespace Lapis.Launcher.Drivers.Tests.Support;

/// <summary>
/// A stand-in for <c>lapis-p2p</c>: answers JSON-RPC from a handler table over in-memory pipes, can push events,
/// and plays the process (stdout <c>daemon.started</c> line, exit). No binary, socket or network.
/// </summary>
public sealed class FakeP2PDaemon : IDaemonLauncher, IRpcConnector
{
    private readonly object _lock = new();
    private readonly List<Stream> _serverOut = [];
    private TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Dictionary<string, Func<JsonElement, object?>> Handlers { get; } = new();

    public List<(string Method, JsonElement Params)> Calls { get; } = [];

    public int Starts { get; private set; }

    public bool EmitStarted { get; set; } = true;

    public string Version { get; set; } = "0.1.0";

    public string Tier { get; set; } = "standard";

    public string[] Features { get; set; } = ["transfer", "transfer.multisource", "pairing", "services", "roles"];

    public FakeP2PDaemon()
    {
        Handlers["v1.capabilities"] = _ => new
        {
            version = Version,
            tier = Tier,
            tags = new[] { "standard" },
            protocols = new { controlApi = "v1", eventsSchema = 1 },
            features = Features.Select(f => new { name = f, status = "stable" }),
        };
        Handlers["v1.status"] = _ => new { deviceId = "AAAAAAA-BBBBBBB", deviceName = "Test", profile = "lapis", version = Version, tier = Tier, controlAddress = "fake", peersConnected = 0, peersTotal = 0, transfers = 0 };
        Handlers["v1.events.subscribe"] = _ => new { ok = true };
        Handlers["v1.daemon.shutdown"] = _ => new { ok = true };
    }

    public IDaemonProcess Start(P2PLaunchSpec spec, Action<string> onOutput)
    {
        Starts++;
        _exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (EmitStarted)
            onOutput(JsonSerializer.Serialize(new { seq = 1, type = "daemon.started", data = new { deviceId = "AAAAAAA-BBBBBBB", controlAddress = "fake" } }));

        return new Proc(this, _exit);
    }

    public Task<Stream> ConnectAsync(string address, CancellationToken cancellationToken)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        var serverOut = toClient.Writer.AsStream();
        var server = new DuplexStream(toServer.Reader.AsStream(), serverOut);
        var client = new DuplexStream(toClient.Reader.AsStream(), toServer.Writer.AsStream());

        lock (_lock)
            _serverOut.Add(serverOut);

        _ = Task.Run(() => ServeAsync(server));
        return Task.FromResult<Stream>(client);
    }

    private async Task ServeAsync(Stream stream)
    {
        var reader = new StreamReader(stream, Encoding.UTF8);

        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var method = root.GetProperty("method").GetString()!;
                var id = root.GetProperty("id").GetInt64();
                var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;

                lock (_lock)
                    Calls.Add((method, parameters));

                JsonObject response = new() { ["jsonrpc"] = "2.0", ["id"] = id };

                try
                {
                    response["result"] = Handlers.TryGetValue(method, out var handler)
                        ? JsonSerializer.SerializeToNode(handler(parameters), JsonRpcClient.Json)
                        : throw new P2PRpcException(-32601, "method not found");
                }
                catch (P2PRpcException ex)
                {
                    response.Remove("result");
                    response["error"] = new JsonObject { ["code"] = ex.Code, ["message"] = ex.Message };
                }

                await stream.WriteAsync(Encoding.UTF8.GetBytes(response.ToJsonString() + "\n"));
                await stream.FlushAsync();
            }
        }
        catch (Exception)
        {
            // Closed
        }
    }

    /// <summary>Pushes a <c>v1.event</c> to every connected client.</summary>
    public async Task PushEventAsync(string type, object data)
    {
        var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "v1.event", @params = new { seq = 1, time = DateTime.UtcNow, type, data } }, JsonRpcClient.Json) + "\n";
        Stream[] outs;

        lock (_lock)
            outs = [.. _serverOut];

        foreach (var output in outs)
        {
            await output.WriteAsync(Encoding.UTF8.GetBytes(line));
            await output.FlushAsync();
        }
    }

    /// <summary>Simulates the process dying and the control socket closing.</summary>
    public void Crash()
    {
        Stream[] outs;

        lock (_lock)
        {
            outs = [.. _serverOut];
            _serverOut.Clear();
        }

        foreach (var output in outs)
            output.Dispose();

        _exit.TrySetResult(1);
    }

    public IReadOnlyList<string> MethodsCalled
    {
        get
        {
            lock (_lock)
                return Calls.Select(c => c.Method).ToList();
        }
    }

    private sealed class Proc(FakeP2PDaemon owner, TaskCompletionSource<int> exit) : IDaemonProcess
    {
        public Task<int> Exited => exit.Task;

        public void Kill() => exit.TrySetResult(0);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Reads from one pipe and writes to the other.</summary>
    private sealed class DuplexStream(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => read.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => write.WriteAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                write.Dispose();
                read.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
