using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.P2P;

public sealed record P2POptions
{
    /// <summary>The release the launcher is built against; a binary of another major.minor is <see cref="P2PStatus.Incompatible"/>.</summary>
    public const string PinnedVersion = "0.1.0";

    /// <summary>The sidecar's folder (identity, config, state): its own profile, never the player's own <c>lapis-p2p</c> one.</summary>
    public string HomeDirectory { get; init; } = "";

    public string Profile { get; init; } = "lapis";

    public string? DeviceName { get; init; }

    /// <summary>Where the binary is; null looks beside the launcher (<c>Data/Libraries/lapis-p2p</c>).</summary>
    public string? BinaryPath { get; init; }

    /// <summary>The binary must match the <c>.sha256</c> file packaged beside it (checked at package time and at every start).</summary>
    public bool RequireChecksum { get; init; } = true;

    public bool AutoStart { get; init; } = true;

    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Delays between restarts after a crash; once they run out the status stays <see cref="P2PStatus.Failed"/>.</summary>
    public IReadOnlyList<TimeSpan> RestartDelays { get; init; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    /// <summary>Features the launcher needs from the binary (<c>lapis-p2p capabilities</c>).</summary>
    public IReadOnlyList<string> RequiredFeatures { get; init; } = ["transfer", "transfer.multisource", "pairing", "services", "roles"];

    public IReadOnlyList<string> EventTypes { get; init; } = ["peer.*", "pair.*", "transfer.*", "services.*", "service.*", "forward.*", "bridge.*"];
}

public sealed record P2PLaunchSpec(string FileName, IReadOnlyList<string> Arguments);

/// <summary>A running sidecar process.</summary>
public interface IDaemonProcess : IAsyncDisposable
{
    /// <summary>Completes with the exit code when the process ends.</summary>
    Task<int> Exited { get; }

    void Kill();
}

/// <summary>Starts the sidecar; <paramref name="onOutput"/> gets each stdout line (the NDJSON event stream) from the first.</summary>
public interface IDaemonLauncher
{
    IDaemonProcess Start(P2PLaunchSpec spec, Action<string> onOutput);
}

/// <summary>The packaged binary and its checksum.</summary>
public sealed record P2PBinaryCheck(string? Path, string? Problem)
{
    public bool IsUsable => Path != null && Problem == null;
}

public static class P2PBinary
{
    public static string FileName => OperatingSystem.IsWindows() ? "lapis-p2p.exe" : "lapis-p2p";

    public static P2PBinaryCheck Check(P2POptions options, string? baseDirectory = null)
    {
        var path = options.BinaryPath ?? System.IO.Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "Data", "Libraries", FileName);

        if (!File.Exists(path))
            return new(null, "The lapis-p2p binary isn't installed.");

        if (!options.RequireChecksum)
            return new(path, null);

        var sumFile = path + ".sha256";

        if (!File.Exists(sumFile))
            return new(path, "The lapis-p2p binary has no .sha256 file beside it.");

        var expected = ExpectedHash(File.ReadAllText(sumFile), System.IO.Path.GetFileName(path));

        if (expected == null)
            return new(path, "The lapis-p2p checksum file is unreadable.");

        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();

        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
            ? new(path, null)
            : new(path, "The lapis-p2p binary doesn't match its SHA-256.");
    }

    /// <summary>The hash in a <c>sha256sum</c>-format file (<c>{hex} *{name}</c>), for <paramref name="fileName"/> or the only line.</summary>
    public static string? ExpectedHash(string contents, string fileName)
    {
        var lines = contents.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split([' ', '\t', '*'], StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length >= 1 && p[0].Length == 64 && p[0].All(Uri.IsHexDigit))
            .ToList();

        var match = lines.FirstOrDefault(p => p.Length > 1 && string.Equals(p[^1], fileName, StringComparison.OrdinalIgnoreCase)) ?? (lines.Count == 1 ? lines[0] : null);
        return match?[0].ToLowerInvariant();
    }
}

/// <summary>
/// Supervises the <c>lapis-p2p</c> sidecar: starts it (<c>daemon --init --json</c> in its own profile), reads its
/// <c>daemon.started</c> line for the control address, connects, checks the capabilities and subscribes to events.
/// A crash restarts it with backoff; <see cref="StopAsync"/> asks it to shut down, then kills it. Without the
/// binary the status is <see cref="P2PStatus.Unavailable"/> and nothing else happens.
/// </summary>
public sealed class P2PDaemon(P2POptions options, IDaemonLauncher launcher, IRpcConnector connector, ILogger<P2PDaemon>? logger = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _supervisor;
    private Task? _supervision;
    private JsonRpcClient? _rpc;
    private P2PClient? _client;
    private IDaemonProcess? _process;
    private P2PStatus _status = P2PStatus.Unavailable;

    public P2PStatus Status => _status;

    /// <summary>Why it isn't running (shown in diagnostics); null while running.</summary>
    public string? StatusDetail { get; private set; }

    public P2PCapabilities? Capabilities { get; private set; }

    public string? DeviceId { get; private set; }

    public P2PClient? Client => _status == P2PStatus.Running ? _client : null;

    public event EventHandler? StatusChanged;

    /// <summary>Every event the sidecar reports, on its read thread; handlers must not block.</summary>
    public event Action<P2PEvent>? EventReceived;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (_supervisor != null)
                return;

            var check = P2PBinary.Check(options);

            if (!check.IsUsable)
            {
                Set(check.Path == null ? P2PStatus.Unavailable : P2PStatus.Failed, check.Problem);
                return;
            }

            Set(P2PStatus.Starting, null);
            _supervisor = new CancellationTokenSource();
            var ct = _supervisor.Token;
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _supervision = Task.Run(() => SuperviseAsync(check.Path!, first, ct), CancellationToken.None);
            await first.Task.WaitAsync(options.StartTimeout + TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The supervisor keeps trying; the status says where it is
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SuperviseAsync(string binary, TaskCompletionSource first, CancellationToken ct)
    {
        var attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            var ran = await RunOnceAsync(binary, first, ct);
            first.TrySetResult();

            if (ct.IsCancellationRequested || _status is P2PStatus.Incompatible)
                break;

            if (ran)
                attempt = 0;

            if (attempt >= options.RestartDelays.Count)
            {
                Set(P2PStatus.Failed, StatusDetail ?? "lapis-p2p kept stopping.");
                break;
            }

            var delay = options.RestartDelays[attempt++];
            logger?.LogWarning("[P2P] lapis-p2p stopped; restarting in {Delay}", delay);

            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            Set(P2PStatus.Starting, null);
        }

        first.TrySetResult();
    }

    /// <summary>One process lifetime; true when it got as far as running.</summary>
    private async Task<bool> RunOnceAsync(string binary, TaskCompletionSource first, CancellationToken ct)
    {
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        IDaemonProcess? process = null;
        JsonRpcClient? rpc = null;

        try
        {
            Directory.CreateDirectory(options.HomeDirectory);

            var args = new List<string> { "--home", options.HomeDirectory, "--profile", options.Profile, "--json", "daemon", "--init" };
            process = launcher.Start(new P2PLaunchSpec(binary, args), line => ReadOutput(line, started));
            _process = process;

            var address = await started.Task.WaitAsync(options.StartTimeout, ct);
            var stream = await connector.ConnectAsync(address, ct);
            rpc = new JsonRpcClient(stream);
            rpc.EventReceived += e => EventReceived?.Invoke(e);

            var client = new P2PClient(rpc);

            // A binary of another build must not be driven blind: look at what it says it is
            var capabilities = await client.CapabilitiesAsync(ct);
            var problem = Incompatibility(capabilities);

            if (problem != null)
            {
                Set(P2PStatus.Incompatible, problem);
                return false;
            }

            await client.SubscribeAsync(options.EventTypes, ct);
            var node = await client.StatusAsync(ct);

            Capabilities = capabilities;
            DeviceId = node?.DeviceId;
            _rpc = rpc;
            _client = client;
            Set(P2PStatus.Running, null);
            first.TrySetResult();
            logger?.LogInformation("[P2P] lapis-p2p {Version} ({Tier}) running as {Device}", capabilities?.Version, capabilities?.Tier, DeviceId);

            // Until the connection or the process ends
            await Task.WhenAny(rpc.Completion, process.Exited).WaitAsync(ct);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[P2P] lapis-p2p couldn't be started");
            StatusDetail = ex is TimeoutException ? "lapis-p2p didn't report that it started." : ex.Message;
            return false;
        }
        finally
        {
            _client = null;
            _rpc = null;
            Capabilities = null;

            if (_status == P2PStatus.Running)
                Set(P2PStatus.Starting, null);

            if (rpc != null)
                await rpc.DisposeAsync();

            if (process != null)
            {
                process.Kill();
                await process.DisposeAsync();
            }

            _process = null;
        }
    }

    /// <summary>Null when the binary is one the launcher can drive, else why not.</summary>
    internal string? Incompatibility(P2PCapabilities? capabilities)
    {
        if (capabilities == null)
            return "lapis-p2p didn't describe itself.";

        if (capabilities.Protocols?.ControlApi is { } api && api != "v1")
            return $"lapis-p2p speaks control API {api}, not v1.";

        if (!SameMajorMinor(capabilities.Version, P2POptions.PinnedVersion))
            return $"lapis-p2p {capabilities.Version} isn't the version this launcher was built for ({P2POptions.PinnedVersion}).";

        if (capabilities.Tier is "core")
            return "lapis-p2p is the core tier; the standard tier is needed.";

        var missing = options.RequiredFeatures.Where(f => !capabilities.Has(f)).ToList();
        return missing.Count == 0 ? null : $"lapis-p2p lacks: {string.Join(", ", missing)}.";
    }

    private static bool SameMajorMinor(string? version, string pinned)
    {
        static string[] Parts(string v) => v.TrimStart('v').Split('.', '-', '+');
        var a = Parts(version ?? "");
        var b = Parts(pinned);
        return a.Length >= 2 && a[0] == b[0] && a[1] == b[1];
    }

    private static void ReadOutput(string line, TaskCompletionSource<string> started)
    {
        if (!line.StartsWith('{'))
            return;

        try
        {
            using var doc = JsonDocument.Parse(line);

            if (doc.RootElement.TryGetProperty("type", out var type) && type.GetString() == "daemon.started"
                && doc.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("controlAddress", out var address)
                && address.GetString() is { Length: > 0 } text)
                started.TrySetResult(text);
        }
        catch (JsonException)
        {
            // Not an event line
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();

        try
        {
            if (_supervisor == null)
                return;

            try
            {
                if (_client != null)
                    await _client.ShutdownAsync(new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token);
            }
            catch (Exception)
            {
                // Killed below
            }

            if (_process is { } process)
            {
                await Task.WhenAny(process.Exited, Task.Delay(TimeSpan.FromSeconds(3)));
                process.Kill();
            }

            _supervisor.Cancel();

            try
            {
                if (_supervision != null)
                    await _supervision.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // Cancelled
            }

            _supervisor.Dispose();
            _supervisor = null;
            _supervision = null;
            Set(P2PStatus.Unavailable, "Stopped.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Set(P2PStatus status, string? detail)
    {
        StatusDetail = detail;

        if (_status == status)
            return;

        _status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

/// <summary>Runs the real binary.</summary>
public sealed class ProcessDaemonLauncher(ILogger? logger = null) : IDaemonLauncher
{
    public IDaemonProcess Start(P2PLaunchSpec spec, Action<string> onOutput)
    {
        var info = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (var argument in spec.Arguments)
            info.ArgumentList.Add(argument);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) logger?.LogDebug("[P2P] {Line}", e.Data); };
        process.Exited += (_, _) => { try { exited.TrySetResult(process.ExitCode); } catch (InvalidOperationException) { exited.TrySetResult(-1); } };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (process.HasExited)
            exited.TrySetResult(process.ExitCode);

        return new Handle(process, exited.Task);
    }

    private sealed class Handle(Process process, Task<int> exited) : IDaemonProcess
    {
        public Task<int> Exited => exited;

        public void Kill()
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // Gone already
            }
        }

        public ValueTask DisposeAsync()
        {
            process.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Connects to the control address: a Windows named pipe (<c>\\.\pipe\name</c>) or a Unix socket path.</summary>
public sealed class LocalRpcConnector : IRpcConnector
{
    public async Task<Stream> ConnectAsync(string address, CancellationToken cancellationToken)
    {
        const string pipePrefix = @"\\.\pipe\";

        if (address.StartsWith(pipePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var pipe = new NamedPipeClientStream(".", address[pipePrefix.Length..], PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000, cancellationToken);
            return pipe;
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(address), cancellationToken);
        return new NetworkStream(socket, ownsSocket: true);
    }
}
