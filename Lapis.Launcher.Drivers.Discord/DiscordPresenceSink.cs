using System.Text.Json.Nodes;
using Lapis.Launcher.Core.Presence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.Discord;

public sealed record DiscordOptions
{
    /// <summary>The Discord application id presence is shown under; empty means not configured (the sink isn't available).</summary>
    public string ClientId { get; init; } = "";

    /// <summary>How often to look for Discord while a game is running and Discord isn't (it may be started later).</summary>
    public TimeSpan ReconnectInterval { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The asset key of the large image uploaded to the Discord application.</summary>
    public string LargeImageKey { get; init; } = "lapis";
}

/// <summary>What <see cref="DiscordPresenceSink"/> sends as the activity: pure, so the privacy modes can be checked.</summary>
public static class DiscordActivity
{
    /// <summary>The activity for <paramref name="state"/> as already filtered by the privacy mode (see <see cref="PresenceState.For"/>).</summary>
    public static JsonObject From(PresenceState state, string largeImageKey)
    {
        var hasDetails = !string.IsNullOrWhiteSpace(state.Details);
        var hasState = !string.IsNullOrWhiteSpace(state.State);

        var activity = new JsonObject
        {
            ["type"] = 0,
            ["details"] = Clip(hasDetails ? state.Details! : state.Title),
            ["timestamps"] = new JsonObject { ["start"] = new DateTimeOffset(DateTime.SpecifyKind(state.StartedOn, DateTimeKind.Utc)).ToUnixTimeSeconds() },
            ["assets"] = new JsonObject { ["large_image"] = largeImageKey, ["large_text"] = Clip(state.Title) },
        };

        // Under the details line: what the game says, else the title when the details already said something
        if (hasState)
            activity["state"] = Clip(state.State!);
        else if (hasDetails)
            activity["state"] = Clip(state.Title);

        if (state.PartySize is > 0 && state.PartyMax is > 0 && state.PartySize <= state.PartyMax)
            activity["party"] = new JsonObject
            {
                ["id"] = state.GameId.ToString("N"),
                ["size"] = new JsonArray(state.PartySize.Value, state.PartyMax.Value),
            };

        return activity;
    }

    /// <summary>Discord rejects strings over 128 characters; fields need at least two.</summary>
    private static string Clip(string text)
    {
        var trimmed = text.Trim();
        trimmed = trimmed.Length > 128 ? trimmed[..127] + "…" : trimmed;
        return trimmed.Length < 2 ? trimmed.PadRight(2) : trimmed;
    }
}

/// <summary>
/// Discord Rich Presence. Holds the presence it should be showing and keeps trying to show it: if Discord isn't
/// running when a game starts, it is found when it starts later (<see cref="DiscordOptions.ReconnectInterval"/>);
/// if Discord closes, the next check reconnects and sends it again. The game's process id travels with the
/// activity so Discord itself drops it if the game crashes, and <see cref="ClearAsync"/> removes it on exit.
/// Never throws: Discord being absent is a normal state.
/// </summary>
public sealed class DiscordPresenceSink(DiscordOptions options, IDiscordTransport transport, ILogger<DiscordPresenceSink>? logger = null) : IPresenceSink, IAsyncDisposable
{
    public const string SinkKey = "discord";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private DiscordIpcSession? _session;
    private PresenceState? _desired;
    private Task? _reconnect;

    public string Key => SinkKey;

    public string DisplayName => "Discord";

    /// <summary>Whether a client id is configured and Discord is connected right now.</summary>
    public bool IsAvailable => !string.IsNullOrWhiteSpace(options.ClientId) && _session is { Ended.IsCompleted: false };

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.ClientId);

    public async Task UpdateAsync(PresenceState state, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return;

        await _gate.WaitAsync(cancellationToken);

        try
        {
            _desired = state;
            await PushLockedAsync(cancellationToken);
            EnsureReconnectLoop();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            _desired = null;

            if (_session is { Ended.IsCompleted: false } session)
                try
                {
                    await session.SetActivityAsync(null, Environment.ProcessId, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    await DropSessionAsync();
                }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Connects if needed and sends the desired presence. Caller holds the gate.</summary>
    private async Task PushLockedAsync(CancellationToken ct)
    {
        if (_desired == null)
            return;

        if (_session is { Ended.IsCompleted: true })
            await DropSessionAsync();

        if (_session == null && !await ConnectLockedAsync(ct))
            return;

        try
        {
            await _session!.SetActivityAsync(DiscordActivity.From(_desired, options.LargeImageKey), _desired.ProcessId ?? Environment.ProcessId, ct);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            logger?.LogDebug(ex, "[Discord] The connection was lost; it will be retried");
            await DropSessionAsync();
        }
    }

    private async Task<bool> ConnectLockedAsync(CancellationToken ct)
    {
        try
        {
            if (await transport.ConnectAsync(ct) is not { } stream)
                return false;

            _session = await DiscordIpcSession.OpenAsync(stream, options.ClientId, options.HandshakeTimeout, ct);

            if (_session != null)
                logger?.LogInformation("[Discord] Connected");

            return _session != null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogDebug(ex, "[Discord] Couldn't connect");
            return false;
        }
    }

    private async Task DropSessionAsync()
    {
        if (_session != null)
            await _session.DisposeAsync();

        _session = null;
    }

    private void EnsureReconnectLoop()
    {
        if (_reconnect is { IsCompleted: false })
            return;

        _reconnect = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(options.ReconnectInterval, _stop.Token);
                    await _gate.WaitAsync(_stop.Token);

                    try
                    {
                        if (_desired == null)
                            return;

                        if (_session == null || _session.Ended.IsCompleted)
                            await PushLockedAsync(_stop.Token);
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "[Discord] A reconnect attempt failed");
                }
            }
        });
    }

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _stop.Cancel();

        try
        {
            await ClearAsync();
        }
        catch (Exception)
        {
            // Closing
        }

        if (_reconnect != null)
            try
            {
                await _reconnect.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // Ended
            }

        await DropSessionAsync();
        _stop.Dispose();
    }
}

public static class DiscordRegistration
{
    public static IServiceCollection AddLapisDiscordDriver(this IServiceCollection services)
    {
        services.TryAddSingleton<DiscordOptions>();
        services.TryAddSingleton<IDiscordTransport>(_ => new DiscordPipeTransport());
        services.TryAddSingleton<DiscordPresenceSink>();
        services.AddSingleton<IPresenceSink>(sp => sp.GetRequiredService<DiscordPresenceSink>());
        return services;
    }
}
