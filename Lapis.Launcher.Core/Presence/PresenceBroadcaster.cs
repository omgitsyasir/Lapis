using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Core.Presence;

/// <summary>What the player allows shown, per sink key; <see cref="Default"/> for the rest.</summary>
public interface IPresencePrivacySource
{
    PresencePrivacy For(string sinkKey);
}

public sealed class FixedPresencePrivacy(PresencePrivacy privacy = PresencePrivacy.GameNameOnly) : IPresencePrivacySource
{
    public PresencePrivacy For(string sinkKey) => privacy;
}

/// <summary>
/// Fans a running game's presence out to every <see cref="IPresenceSink"/>, under the player's privacy mode for
/// each. The launch flow calls <see cref="GameStartedAsync"/> and, in a <c>finally</c>, <see cref="GameExitedAsync"/>
/// (a crash is an exit too); the game's own Rich Presence (Lapis GBE's <c>presence.update</c>) arrives through
/// <see cref="ApplyGamePresenceAsync"/> and is merged into what's shown. A sink that throws is logged and skipped:
/// presence never reaches a launch.
/// </summary>
public sealed class PresenceBroadcaster(IEnumerable<IPresenceSink> sinks, IPresencePrivacySource? privacy = null, ILogger<PresenceBroadcaster>? logger = null)
{
    private readonly IPresencePrivacySource _privacy = privacy ?? new FixedPresencePrivacy();
    private readonly object _lock = new();
    private readonly Dictionary<Guid, PresenceState> _current = [];
    private Guid? _shown;

    /// <summary>The game whose presence is on show (the most recent one running), if any.</summary>
    public Guid? Shown
    {
        get
        {
            lock (_lock)
                return _shown;
        }
    }

    public Task GameStartedAsync(PresenceState state, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _current[state.GameId] = state;
            _shown = state.GameId;
        }

        return PushAsync(state, cancellationToken);
    }

    /// <summary>The game said what the player is doing (a null part keeps the earlier value; <paramref name="clear"/> drops the game's own details).</summary>
    public Task ApplyGamePresenceAsync(Guid gameId, string? details, string? state, int? partySize, int? partyMax, bool clear = false, CancellationToken cancellationToken = default)
    {
        PresenceState merged;

        lock (_lock)
        {
            if (!_current.TryGetValue(gameId, out var existing))
                return Task.CompletedTask;

            merged = clear
                ? existing with { Details = null, State = null, PartySize = null, PartyMax = null }
                : existing with
                {
                    Details = details ?? existing.Details,
                    State = state ?? existing.State,
                    PartySize = partySize ?? existing.PartySize,
                    PartyMax = partyMax ?? existing.PartyMax,
                };

            _current[gameId] = merged;

            if (_shown != gameId)
                return Task.CompletedTask;
        }

        return PushAsync(merged, cancellationToken);
    }

    /// <summary>The game ended (normally or not): its presence is cleared; an older game still running is shown again.</summary>
    public async Task GameExitedAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        PresenceState? next = null;

        lock (_lock)
        {
            _current.Remove(gameId);

            if (_shown == gameId)
            {
                _shown = _current.Keys.FirstOrDefault() is var id && _current.ContainsKey(id) ? id : null;
                next = _shown is { } shown ? _current[shown] : null;
            }
            else
            {
                return;
            }
        }

        if (next != null)
        {
            await PushAsync(next, cancellationToken);
            return;
        }

        foreach (var sink in sinks)
            try
            {
                await sink.ClearAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogDebug(ex, "[Presence] {Sink} couldn't clear", sink.Key);
            }
    }

    /// <summary>Clears every sink (shutdown).</summary>
    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _current.Clear();
            _shown = null;
        }

        foreach (var sink in sinks)
            try
            {
                await sink.ClearAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogDebug(ex, "[Presence] {Sink} couldn't clear", sink.Key);
            }
    }

    private async Task PushAsync(PresenceState state, CancellationToken ct)
    {
        foreach (var sink in sinks)
            try
            {
                var visible = state.For(_privacy.For(sink.Key));

                if (visible == null)
                    await sink.ClearAsync(ct);
                else
                    await sink.UpdateAsync(visible, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogDebug(ex, "[Presence] {Sink} couldn't update", sink.Key);
            }
    }
}
