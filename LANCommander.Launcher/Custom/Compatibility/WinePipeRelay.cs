using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>
/// The relay's stdio protocol, one frame per line (UTF-8, <c>\n</c>), both ways:
/// <c>O {id}</c> a game connected to the pipe, <c>D {id} {line}</c> one NDJSON line, <c>C {id}</c> that
/// connection closed. The relay (<c>lapis-pipe-relay.exe</c>, inside Wine) sends all three; the launcher sends
/// <c>D</c> and <c>C</c>. Ids are the relay's, starting at 1. Mirrored in <c>LANCommander.Custom.WinePipeRelay</c>.
/// </summary>
public static class RelayFrames
{
    public const char Open = 'O';
    public const char Data = 'D';
    public const char Close = 'C';

    /// <summary>What the relay writes to stderr once its first pipe instance is listening.</summary>
    public const string ReadySignal = "lapis-relay: listening";

    public static string FormatOpen(int id) => $"O {id}";

    /// <summary>A data frame. Line breaks in <paramref name="payload"/> would split it, so they're dropped.</summary>
    public static string FormatData(int id, string payload) => $"D {id} {payload.Replace("\r", "").Replace("\n", "")}";

    public static string FormatClose(int id) => $"C {id}";

    public static bool TryParse(string? line, out char kind, out int id, out string payload)
    {
        kind = '\0';
        id = 0;
        payload = "";

        if (string.IsNullOrEmpty(line) || line.Length < 3 || line[1] != ' ')
            return false;

        kind = line[0];

        if (kind is not (Open or Data or Close))
            return false;

        var rest = line.AsSpan(2);
        var space = rest.IndexOf(' ');
        var idText = space < 0 ? rest : rest[..space];

        if (!int.TryParse(idText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out id) || id <= 0)
            return false;

        if (kind == Data)
        {
            if (space < 0)
                return false;

            payload = rest[(space + 1)..].ToString().TrimEnd('\r');
        }

        return true;
    }
}

/// <summary>
/// The launcher's half of the relay: reads frames from the relay's stdout and, for each game connection inside
/// Wine, opens a connection to the bridge's Unix socket, so the bridge sees one client per pipe client (each gets
/// its own <c>state.sync</c>). Lines go both ways untouched. Ends when the relay's output ends.
/// </summary>
public sealed class WinePipeRelayHost(TextReader fromRelay, Stream toRelay, Func<CancellationToken, Task<Stream>> connect, ILogger? logger = null)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>Connections open now.</summary>
    public int ConnectionCount => _clients.Count;

    /// <summary>Connects a host to a running bridge's Unix socket.</summary>
    public static Func<CancellationToken, Task<Stream>> UnixSocket(string path) => async ct =>
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new NetworkStream(socket, ownsSocket: true);
    };

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await fromRelay.ReadLineAsync(cancellationToken);

                if (line == null)
                    break;

                if (!RelayFrames.TryParse(line, out var kind, out var id, out var payload))
                {
                    logger?.LogDebug("[Bridge] Relay sent an unreadable frame: {Line}", line.Length > 200 ? line[..200] : line);
                    continue;
                }

                switch (kind)
                {
                    case RelayFrames.Open:
                        await OpenAsync(id, cancellationToken);
                        break;

                    case RelayFrames.Data when _clients.TryGetValue(id, out var client):
                        await client.WriteLineAsync(payload, cancellationToken);
                        break;

                    case RelayFrames.Close when _clients.TryRemove(id, out var closed):
                        closed.Dispose();
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            logger?.LogDebug(ex, "[Bridge] Relay output ended");
        }
        finally
        {
            foreach (var id in _clients.Keys.ToList())
            {
                if (_clients.TryRemove(id, out var client))
                    client.Dispose();
            }
        }
    }

    private async Task OpenAsync(int id, CancellationToken cancellationToken)
    {
        Stream stream;

        try
        {
            stream = await connect(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "[Bridge] Relay couldn't reach the bridge socket for pipe client {Id}", id);
            await SendAsync(RelayFrames.FormatClose(id), cancellationToken);
            return;
        }

        var client = new Client(stream);

        if (_clients.TryRemove(id, out var stale))
            stale.Dispose();

        _clients[id] = client;

        // The bridge's lines (state.sync, achievement.unlock...) back to that pipe client
        client.Pump = Task.Run(async () =>
        {
            try
            {
                using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

                while (await reader.ReadLineAsync(client.Cancellation.Token) is { } line)
                    await SendAsync(RelayFrames.FormatData(id, line), client.Cancellation.Token);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
            {
            }

            // The bridge hung up first: close the pipe client too
            if (_clients.TryRemove(new KeyValuePair<int, Client>(id, client)))
            {
                client.Dispose();

                try
                {
                    await SendAsync(RelayFrames.FormatClose(id), CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                }
            }
        });
    }

    private async Task SendAsync(string frame, CancellationToken cancellationToken)
    {
        var bytes = Utf8.GetBytes(frame + "\n");

        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            await toRelay.WriteAsync(bytes, cancellationToken);
            await toRelay.FlushAsync(cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private sealed class Client(Stream stream) : IDisposable
    {
        private readonly SemaphoreSlim _lock = new(1, 1);

        public CancellationTokenSource Cancellation { get; } = new();

        public Task? Pump { get; set; }

        public async Task WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            var bytes = Utf8.GetBytes(line + "\n");

            await _lock.WaitAsync(cancellationToken);

            try
            {
                await stream.WriteAsync(bytes, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
            }
            finally
            {
                _lock.Release();
            }
        }

        public void Dispose()
        {
            Cancellation.Cancel();
            stream.Dispose();
        }
    }
}

/// <summary>
/// Runs <c>lapis-pipe-relay.exe</c> in a game's prefix through the game's own runner, so a Windows game under
/// Proton or Wine reaches the bridge on <c>\\.\pipe\{name}</c> while the launcher listens on a Unix socket. The
/// relay is copied into the prefix's folder first (umu's container sees the home folder, not always the
/// launcher's). Under Proton and umu it waits for the prefix to exist (the game's first launch creates it), then
/// runs with <c>runinprefix</c>, which skips Proton's setup and keeps stdio attached. Needs Mono in the prefix
/// (Proton installs wine-mono; system Wine needs its <c>wine-mono</c> package). Fails soft: the game runs either way.
/// </summary>
public sealed class WinePipeRelayProcess : IAsyncDisposable
{
    public const string RelayFileName = "lapis-pipe-relay.exe";

    private static readonly TimeSpan PrefixWait = TimeSpan.FromMinutes(2);

    private readonly CancellationTokenSource _cancellation = new();
    private readonly ILogger _logger;
    private Process? _process;
    private Task? _run;

    private WinePipeRelayProcess(ILogger logger) => _logger = logger;

    /// <summary>The relay shipped beside the launcher.</summary>
    public static string BundledRelayPath => Path.Combine(AppContext.BaseDirectory, RelayFileName);

    /// <summary>
    /// Starts relaying <paramref name="pipeName"/> to <paramref name="socketPath"/> in the background, with the
    /// game's environment (prefix variables included). Null when the relay isn't bundled.
    /// </summary>
    public static WinePipeRelayProcess? Start(
        CompatibilityLaunchPlan plan, string pipeName, string socketPath, IEnumerable<KeyValuePair<string, string?>> gameEnvironment, ILogger logger)
    {
        if (plan.Runner == null || plan.CompatDataPath == null)
            return null;

        if (!File.Exists(BundledRelayPath))
        {
            logger.LogWarning("[Bridge] {Relay} isn't beside the launcher; the game's named pipe can't reach the bridge", RelayFileName);
            return null;
        }

        var relay = new WinePipeRelayProcess(logger);
        var environment = gameEnvironment.ToList();

        relay._run = Task.Run(() => relay.RunAsync(plan, pipeName, socketPath, environment));

        return relay;
    }

    /// <summary>The relay's command for a plan: the plan's runner, with Proton's <c>runinprefix</c> verb.</summary>
    public static (string FileName, string Arguments) BuildCommand(CompatibilityLaunchPlan plan, string relayPath, string pipeName)
        => CompatibilityLaunchPlanner.BuildCommand(plan.Runner!, relayPath, CompatibilityLaunchPlanner.Quote(pipeName), protonVerb: "runinprefix");

    private async Task RunAsync(CompatibilityLaunchPlan plan, string pipeName, string socketPath, List<KeyValuePair<string, string?>> environment)
    {
        var token = _cancellation.Token;

        try
        {
            var relayPath = CopyIntoPrefix(plan.CompatDataPath!);

            if (plan.Runner!.IsProtonBased && !await WaitForPrefixAsync(plan.WinePrefix!, token))
            {
                _logger.LogWarning("[Bridge] Game prefix {Prefix} wasn't created within {Wait}; the pipe relay isn't running", plan.WinePrefix, PrefixWait);
                return;
            }

            var (fileName, arguments) = BuildCommand(plan, relayPath, pipeName);
            var startInfo = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(relayPath)!,
            };

            foreach (var (name, value) in environment)
                startInfo.Environment[name] = value;

            // The relay isn't the game: no per-game fixes, and no Proton setup (the game's launch does that)
            startInfo.Environment["PROTON_VERB"] = "runinprefix";
            startInfo.Environment["GAMEID"] = "0";
            startInfo.Environment["UMU_RUNTIME_UPDATE"] = "0";

            var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The relay didn't start");
            Volatile.Write(ref _process, process);

            // Disposed while it was starting: DisposeAsync cancelled before it could see the process, so stop it here
            // (whichever side takes it from _process stops it), or it would outlive the game and keep the prefix's
            // wineserver running
            if (token.IsCancellationRequested)
            {
                if (Interlocked.Exchange(ref _process, null) is { } started)
                    await StopProcessAsync(started);

                return;
            }

            _logger.LogInformation("[Bridge] Pipe relay \\\\.\\pipe\\{Pipe} -> {Socket} started through {Runner} (pid {Pid})", pipeName, socketPath, plan.Runner.Label, process.Id);

            _ = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync(token) is { } line)
                        _logger.LogDebug("[Bridge] relay: {Line}", line);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }, CancellationToken.None);

            var host = new WinePipeRelayHost(process.StandardOutput, process.StandardInput.BaseStream, WinePipeRelayHost.UnixSocket(socketPath), _logger);

            await host.RunAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Bridge] The pipe relay for {Pipe} failed; the game runs without it", pipeName);
        }
    }

    private static string CopyIntoPrefix(string compatDataPath)
    {
        var folder = Path.Combine(compatDataPath, "lapis");
        var target = Path.Combine(folder, RelayFileName);

        Directory.CreateDirectory(folder);

        foreach (var source in new[] { BundledRelayPath, BundledRelayPath + ".config" })
        {
            if (!File.Exists(source))
                continue;

            var destination = Path.Combine(folder, Path.GetFileName(source));
            var from = new FileInfo(source);
            var to = new FileInfo(destination);

            if (!to.Exists || to.Length != from.Length || to.LastWriteTimeUtc < from.LastWriteTimeUtc)
                File.Copy(source, destination, overwrite: true);
        }

        return target;
    }

    private static async Task<bool> WaitForPrefixAsync(string winePrefix, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + PrefixWait;
        var marker = Path.Combine(winePrefix, "system.reg");

        while (!File.Exists(marker))
        {
            if (DateTime.UtcNow > deadline)
                return false;

            await Task.Delay(500, cancellationToken);
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();

        // Cancel first, then take the process: RunAsync either already published it (taken here) or sees the
        // cancellation after starting it (and stops it itself)
        if (Interlocked.Exchange(ref _process, null) is { } process)
            await StopProcessAsync(process);

        if (_run != null)
        {
            try
            {
                await _run.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
            }
        }

        _cancellation.Dispose();
        _logger.LogDebug("[Bridge] Pipe relay stopped");
    }

    /// <summary>Closes the relay's input (its signal to exit), and kills it if it hasn't gone within 3 s.</summary>
    private static async Task StopProcessAsync(Process process)
    {
        try
        {
            process.StandardInput.Close();

            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(wait.Token);
        }
        catch (Exception)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }
        }
        finally
        {
            process.Dispose();
        }
    }
}
