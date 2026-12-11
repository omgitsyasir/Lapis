using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lapis.Launcher.Drivers.Discord;

public enum DiscordOpcode
{
    Handshake = 0,
    Frame = 1,
    Close = 2,
    Ping = 3,
    Pong = 4,
}

/// <summary>Discord's IPC framing: <c>int32 opcode, int32 length</c> (little endian), then that many bytes of UTF-8 JSON.</summary>
public static class DiscordFraming
{
    public const int MaxPayload = 64 * 1024;

    public static byte[] Encode(DiscordOpcode opcode, string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, (int)opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), payload.Length);
        payload.CopyTo(frame, 8);
        return frame;
    }

    /// <summary>Reads one frame; null at the end of the stream.</summary>
    public static async Task<(DiscordOpcode Opcode, string Json)?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[8];

        if (!await ReadExactAsync(stream, header, cancellationToken))
            return null;

        var opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));

        if (length is < 0 or > MaxPayload)
            throw new InvalidDataException($"A Discord frame of {length} bytes is not valid.");

        var payload = new byte[length];

        if (!await ReadExactAsync(stream, payload, cancellationToken))
            return null;

        return ((DiscordOpcode)opcode, Encoding.UTF8.GetString(payload));
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var read = 0;

        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);

            if (n == 0)
                return false;

            read += n;
        }

        return true;
    }
}

/// <summary>Where Discord listens: the places its IPC endpoint can be, in the order to try them.</summary>
public static class DiscordIpcPaths
{
    public const int Slots = 10;

    /// <summary>Sub-folders a sandboxed Discord puts its socket in, beside the plain one.</summary>
    public static readonly IReadOnlyList<string> SandboxFolders = ["", "app/com.discordapp.Discord", "app/com.discordapp.DiscordCanary", "snap.discord", "snap.discord-canary"];

    /// <summary>Windows named pipes.</summary>
    public static IEnumerable<string> Windows()
        => Enumerable.Range(0, Slots).Select(i => $@"\\.\pipe\discord-ipc-{i}");

    /// <summary>
    /// Unix sockets: for each of <c>XDG_RUNTIME_DIR</c>, <c>TMPDIR</c>, <c>TMP</c>, <c>TEMP</c> and <c>/tmp</c>, the
    /// plain folder and the Flatpak and Snap ones, slots 0 to 9. The slot loop is innermost, so a running Discord
    /// in any folder is found at its lowest slot first.
    /// </summary>
    public static IEnumerable<string> Unix(Func<string, string?> env)
    {
        var roots = new[] { env("XDG_RUNTIME_DIR"), env("TMPDIR"), env("TMP"), env("TEMP"), "/tmp" }
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r!.TrimEnd('/'))
            .Distinct(StringComparer.Ordinal);

        foreach (var root in roots)
            foreach (var sandbox in SandboxFolders)
                for (var i = 0; i < Slots; i++)
                    yield return sandbox.Length == 0 ? $"{root}/discord-ipc-{i}" : $"{root}/{sandbox}/discord-ipc-{i}";
    }

    public static IEnumerable<string> ForThisSystem() => OperatingSystem.IsWindows() ? Windows() : Unix(Environment.GetEnvironmentVariable);
}

/// <summary>Opens a connection to a running Discord (a port, so the handshake and reconnects are testable without one).</summary>
public interface IDiscordTransport
{
    /// <summary>A connected duplex stream to Discord, or null when none is running.</summary>
    Task<Stream?> ConnectAsync(CancellationToken cancellationToken);
}

public sealed class DiscordPipeTransport(Func<IEnumerable<string>>? paths = null) : IDiscordTransport
{
    public async Task<Stream?> ConnectAsync(CancellationToken cancellationToken)
    {
        foreach (var path in (paths ?? DiscordIpcPaths.ForThisSystem)())
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var pipe = new NamedPipeClientStream(".", path[@"\\.\pipe\".Length..], PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(100, cancellationToken);
                    return pipe;
                }

                if (!File.Exists(path))
                    continue;

                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or UnauthorizedAccessException)
            {
                // This slot isn't Discord's; the next
            }
        }

        return null;
    }
}

/// <summary>One Discord IPC session: handshake, then activity commands; answers pings; ends when Discord closes it.</summary>
public sealed class DiscordIpcSession : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _reader;

    private DiscordIpcSession(Stream stream) => _stream = stream;

    /// <summary>Completes when the connection ends.</summary>
    public Task Ended => _reader ?? Task.CompletedTask;

    /// <summary>Sends the handshake and waits for <c>READY</c>; null if Discord doesn't accept it in time.</summary>
    public static async Task<DiscordIpcSession?> OpenAsync(Stream stream, string clientId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var session = new DiscordIpcSession(stream);
        session._reader = Task.Run(session.ReadLoopAsync, CancellationToken.None);

        try
        {
            await session.SendAsync(DiscordOpcode.Handshake, new JsonObject { ["v"] = 1, ["client_id"] = clientId }.ToJsonString(), cancellationToken);

            if (await session._ready.Task.WaitAsync(timeout, cancellationToken))
                return session;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            // Not usable
        }

        await session.DisposeAsync();
        return null;
    }

    /// <summary>Sets the activity (<c>SET_ACTIVITY</c>); a null <paramref name="activity"/> clears it.</summary>
    public Task SetActivityAsync(JsonObject? activity, int processId, CancellationToken cancellationToken)
    {
        var args = new JsonObject { ["pid"] = processId };

        if (activity != null)
            args["activity"] = activity;
        else
            args["activity"] = null;

        var command = new JsonObject { ["cmd"] = "SET_ACTIVITY", ["args"] = args, ["nonce"] = Guid.NewGuid().ToString() };
        return SendAsync(DiscordOpcode.Frame, command.ToJsonString(), cancellationToken);
    }

    private async Task SendAsync(DiscordOpcode opcode, string json, CancellationToken ct)
    {
        await _write.WaitAsync(ct);

        try
        {
            await _stream.WriteAsync(DiscordFraming.Encode(opcode, json), ct);
            await _stream.FlushAsync(ct);
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested && await DiscordFraming.ReadAsync(_stream, _stop.Token) is { } frame)
            {
                switch (frame.Opcode)
                {
                    case DiscordOpcode.Ping:
                        await SendAsync(DiscordOpcode.Pong, frame.Json, _stop.Token);
                        break;

                    case DiscordOpcode.Close:
                        _ready.TrySetResult(false);
                        return;

                    case DiscordOpcode.Frame:
                        if (IsReady(frame.Json))
                            _ready.TrySetResult(true);
                        break;
                }
            }
        }
        catch (Exception)
        {
            // Ended below
        }
        finally
        {
            _ready.TrySetResult(false);
        }
    }

    private static bool IsReady(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("evt", out var evt) && evt.GetString() == "READY";
        }
        catch (JsonException)
        {
            return false;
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
            // Already closed
        }

        try
        {
            if (_reader != null)
                await _reader.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // The loop ends itself
        }

        _stop.Dispose();
    }
}
