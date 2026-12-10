namespace Lapis.Launcher.Records.Models;

// The JSON columns of GameRecord. Each carries its own SchemaVersion, so a later launcher can read an older
// shape. Compared by value (serialized), so an unchanged profile is never written back.

/// <summary>How the game plays with others.</summary>
public sealed record MultiplayerProfile
{
    public int SchemaVersion { get; init; } = 1;
    public bool Singleplayer { get; init; }
    public IReadOnlyList<MultiplayerModeProfile> Modes { get; init; } = [];

    public bool Equals(MultiplayerProfile? other)
        => other is not null && SchemaVersion == other.SchemaVersion && Singleplayer == other.Singleplayer && Modes.SequenceEqual(other.Modes);

    public override int GetHashCode() => HashCode.Combine(SchemaVersion, Singleplayer, Modes.Count);
}

/// <param name="Type">e.g. <c>Local</c>, <c>LAN</c>, <c>Online</c>.</param>
/// <param name="Protocol">e.g. <c>TCPIP</c>, <c>IPX</c>.</param>
public sealed record MultiplayerModeProfile(string Type, string? Protocol, int MinPlayers, int MaxPlayers, int Spectators, string? Description);

/// <summary>The player's progress in the game, as this launcher knows it.</summary>
public sealed record ProgressionState
{
    public int SchemaVersion { get; init; } = 1;
    public DateTime? FirstPlayedOn { get; init; }
    public DateTime? LastPlayedOn { get; init; }
    public long PlaytimeSeconds { get; init; }
    public int SessionCount { get; init; }
}

/// <summary>The <c>LANCommander.db</c> row a record was adopted from, as last seen.</summary>
public sealed record LegacyImportProfile
{
    public int SchemaVersion { get; init; } = 1;
    public Guid LegacyGameId { get; init; }
    public string ServerKey { get; init; } = "";
    public string? GameType { get; init; }
    public bool Installed { get; init; }
    public string? InstallDirectory { get; init; }
    public string? InstalledVersion { get; init; }
    public Guid? InstalledVersionId { get; init; }
    public DateTime? InstalledOn { get; init; }
}

/// <summary>Which save sync providers a game uses, by key, in order of preference.</summary>
public sealed record SaveSyncPolicy
{
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Provider keys (e.g. <c>lapis-server</c>, <c>local-folder</c>); empty for the launcher's default.</summary>
    public IReadOnlyList<string> Providers { get; init; } = [];

    /// <summary>The game's saves don't sync at all.</summary>
    public bool Disabled { get; init; }

    public bool Equals(SaveSyncPolicy? other)
        => other is not null && SchemaVersion == other.SchemaVersion && Disabled == other.Disabled && Providers.SequenceEqual(other.Providers);

    public override int GetHashCode() => HashCode.Combine(SchemaVersion, Disabled, Providers.Count);
}
