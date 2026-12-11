namespace Lapis.Launcher.Core.Presence;

/// <summary>
/// Somewhere a running game's presence is shown: Discord, paired peers, a server. Sinks fail soft and must clear
/// what they showed on exit and after a crash.
/// </summary>
public interface IPresenceSink
{
    string Key { get; }

    string DisplayName { get; }

    bool IsAvailable { get; }

    Task UpdateAsync(PresenceState state, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

public enum PresencePrivacy
{
    Off,

    /// <summary>Only the game's title.</summary>
    GameOnly,

    /// <summary>The title plus what the game reports (details, party, elapsed time).</summary>
    Full,
}

/// <param name="Details">What the game says the player is doing.</param>
public sealed record PresenceState(
    Guid GameId,
    string Title,
    DateTime StartedOn,
    string? Details = null,
    string? State = null,
    int? PartySize = null,
    int? PartyMax = null,
    string? LargeImageUrl = null)
{
    /// <summary>The state as a sink may show it under <paramref name="privacy"/>; null for nothing at all.</summary>
    public PresenceState? For(PresencePrivacy privacy) => privacy switch
    {
        PresencePrivacy.Off => null,
        PresencePrivacy.GameOnly => this with { Details = null, State = null, PartySize = null, PartyMax = null },
        _ => this,
    };
}
