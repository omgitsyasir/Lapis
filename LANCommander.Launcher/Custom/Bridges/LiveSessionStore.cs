using System;
using System.Collections.Generic;
using System.Linq;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>A stat as this session saw it: its first value, its latest, and the change between.</summary>
public sealed record LiveStat(string Name, double Start, double Current, DateTime UpdatedAt)
{
    public double Delta => Current - Start;
}

/// <summary>What a running game has told the launcher this session, for the overlay. A copy; never changes.</summary>
public sealed record LiveSessionSnapshot(
    Guid GameId,
    DateTime StartedAt,
    IReadOnlyDictionary<string, string> Presence,
    IReadOnlyList<LiveStat> Stats,
    IReadOnlyList<CloudFileTelemetry> RecentCloudFiles,
    int CloudWrites,
    long CloudBytesWritten)
{
    /// <summary>The presence line to show: <c>status</c>, else <c>steam_display</c>, else null.</summary>
    public string? StatusText => LiveSessionStore.StatusTextFor(Presence);

    public CloudFileTelemetry? LastCloudFile => RecentCloudFiles.Count > 0 ? RecentCloudFiles[^1] : null;

    public TimeSpan Elapsed(DateTime now) => now > StartedAt ? now - StartedAt : TimeSpan.Zero;
}

/// <summary>
/// The live Rich Presence, session stats and save activity of each running game, from the telemetry its
/// v2 bridge sends (<see cref="BridgePayloadMapper.MapTelemetry"/>). Memory only: a session's state is gone
/// when the game exits. Safe from any thread; <see cref="Changed"/> is raised on the thread that applied.
/// </summary>
public sealed class LiveSessionStore
{
    /// <summary>How many cloud file events a session keeps.</summary>
    public const int CloudFileHistory = 20;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Session> _sessions = new();
    private readonly Func<DateTime> _clock;

    public LiveSessionStore() : this(() => DateTime.UtcNow)
    {
    }

    internal LiveSessionStore(Func<DateTime> clock) => _clock = clock;

    /// <summary>Raised with the game whose live state changed (began, ended, or got telemetry).</summary>
    public event Action<Guid>? Changed;

    /// <summary>A game launched: starts its session afresh.</summary>
    public void Begin(Guid gameId)
    {
        lock (_gate)
            _sessions[gameId] = new Session(_clock());

        Changed?.Invoke(gameId);
    }

    /// <summary>A game exited: forgets its session.</summary>
    public void End(Guid gameId)
    {
        bool removed;

        lock (_gate)
            removed = _sessions.Remove(gameId);

        if (removed)
            Changed?.Invoke(gameId);
    }

    /// <summary>Applies telemetry; a game with no session yet gets one.</summary>
    public void Apply(Guid gameId, IEnumerable<BridgeTelemetry> telemetry)
    {
        var any = false;

        lock (_gate)
        {
            if (!_sessions.TryGetValue(gameId, out var session))
                _sessions[gameId] = session = new Session(_clock());

            foreach (var item in telemetry)
            {
                any = true;

                switch (item)
                {
                    case PresenceUpdateTelemetry { Value: null or "" } cleared:
                        session.Presence.Remove(cleared.Key);
                        break;

                    case PresenceUpdateTelemetry update:
                        session.Presence[update.Key] = update.Value!;
                        break;

                    case PresenceClearTelemetry:
                        session.Presence.Clear();
                        break;

                    case StatUpdateTelemetry stat:
                        session.Stats[stat.Name] = session.Stats.TryGetValue(stat.Name, out var known)
                            ? known with { Current = stat.Value, UpdatedAt = stat.At }
                            : new LiveStat(stat.Name, stat.Value, stat.Value, stat.At);
                        break;

                    case CloudFileTelemetry file:
                        session.CloudFiles.Add(file);

                        if (session.CloudFiles.Count > CloudFileHistory)
                            session.CloudFiles.RemoveAt(0);

                        if (file.Op != "delete")
                        {
                            session.CloudWrites++;
                            session.CloudBytes += Math.Max(0, file.Bytes ?? 0);
                        }

                        break;
                }
            }
        }

        if (any)
            Changed?.Invoke(gameId);
    }

    /// <summary>A copy of the game's session; null when it isn't running.</summary>
    public LiveSessionSnapshot? Get(Guid gameId)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(gameId, out var s))
                return null;

            return new LiveSessionSnapshot(
                gameId,
                s.StartedAt,
                new Dictionary<string, string>(s.Presence, StringComparer.OrdinalIgnoreCase),
                s.Stats.Values.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                s.CloudFiles.ToList(),
                s.CloudWrites,
                s.CloudBytes);
        }
    }

    /// <summary>The presence line games set for friends lists: <c>status</c>, else <c>steam_display</c>.</summary>
    public static string? StatusTextFor(IReadOnlyDictionary<string, string> presence)
    {
        foreach (var key in new[] { "status", "steam_display" })
        {
            if (presence.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return null;
    }

    private sealed class Session(DateTime startedAt)
    {
        public DateTime StartedAt { get; } = startedAt;

        public Dictionary<string, string> Presence { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, LiveStat> Stats { get; } = new(StringComparer.Ordinal);

        public List<CloudFileTelemetry> CloudFiles { get; } = new();

        public int CloudWrites { get; set; }

        public long CloudBytes { get; set; }
    }
}
