using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Developer;

/// <summary>What a dev log line is about; the viewer filters on it.</summary>
public enum DevLogCategory
{
    Bridge,
    Launch,
    Sync,
}

public sealed record DevLogEntry(DateTime Time, LogLevel Level, DevLogCategory Category, string Source, string Message)
{
    public override string ToString()
        => $"{Time.ToLocalTime():HH:mm:ss.fff} [{Category}] {LevelText(Level)} {Message}";

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "   ",
    };
}

/// <summary>
/// The last few thousand bridge, launch and sync log lines, kept in memory for the Developer Options log
/// viewer. Filled by <see cref="DevLogProvider"/> from the launcher's ordinary logging, so whatever the
/// viewer shows is also in the log files.
/// </summary>
public sealed class LapisDevLog
{
    public const int Capacity = 2000;

    private readonly LinkedList<DevLogEntry> _entries = new();
    private readonly object _gate = new();

    /// <summary>Raised, on any thread, after an entry is added.</summary>
    public event Action<DevLogEntry>? EntryAdded;

    /// <summary>Raised after <see cref="Clear"/>.</summary>
    public event Action? Cleared;

    public void Add(DevLogEntry entry)
    {
        lock (_gate)
        {
            _entries.AddLast(entry);

            while (_entries.Count > Capacity)
                _entries.RemoveFirst();
        }

        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<DevLogEntry> Snapshot()
    {
        lock (_gate)
            return _entries.ToList();
    }

    public void Clear()
    {
        lock (_gate)
            _entries.Clear();

        Cleared?.Invoke();
    }
}

/// <summary>
/// Copies log lines about bridges, launches and achievement or save sync into <see cref="LapisDevLog"/>.
/// The logger's category decides which (lines from elsewhere are left out), unless the message starts with
/// <c>[Bridge]</c>, <c>[Launch]</c> or <c>[Sync]</c>, as <see cref="LapisDevTrace"/>'s do.
/// </summary>
public sealed class DevLogProvider(LapisDevLog log) : ILoggerProvider
{
    private static readonly (string Prefix, DevLogCategory Category, LogLevel Minimum)[] Categories =
    [
        ("LANCommander.Launcher.Custom.Bridges", DevLogCategory.Bridge, LogLevel.Debug),
        ("LANCommander.Launcher.Custom.Achievements", DevLogCategory.Sync, LogLevel.Debug),
        ("LANCommander.Launcher.Custom.CloudSync", DevLogCategory.Sync, LogLevel.Debug),
        ("LANCommander.Launcher.Custom.Lapis", DevLogCategory.Sync, LogLevel.Debug),
        ("LANCommander.Launcher.Custom.Developer", DevLogCategory.Sync, LogLevel.Debug),
        ("LANCommander.SDK.Clients.SaveClient", DevLogCategory.Sync, LogLevel.Information),
        ("LANCommander.Launcher.Services.SaveService", DevLogCategory.Sync, LogLevel.Information),
        ("LANCommander.SDK.Clients.GameClient", DevLogCategory.Launch, LogLevel.Information),
        ("LANCommander.SDK.ProcessExecutionContext", DevLogCategory.Launch, LogLevel.Information),
        ("LANCommander.Launcher.Services.GameService", DevLogCategory.Launch, LogLevel.Information),
        ("LANCommander.Launcher.Services.PlaySessionService", DevLogCategory.Launch, LogLevel.Information),
        ("LANCommander.Launcher.Services.Interposer", DevLogCategory.Launch, LogLevel.Information),
    ];

    public ILogger CreateLogger(string categoryName)
    {
        var match = Categories.FirstOrDefault(c => categoryName.StartsWith(c.Prefix, StringComparison.Ordinal));

        return match.Prefix != null
            ? new DevLogger(log, categoryName, match.Category, match.Minimum)
            : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    }

    public void Dispose()
    {
    }

    /// <summary>The tag a message carries, if it starts with one.</summary>
    internal static bool TryReadTag(string message, out DevLogCategory category, out string rest)
    {
        foreach (var candidate in Enum.GetValues<DevLogCategory>())
        {
            var tag = $"[{candidate}] ";

            if (message.StartsWith(tag, StringComparison.Ordinal))
            {
                category = candidate;
                rest = message[tag.Length..];
                return true;
            }
        }

        category = default;
        rest = message;
        return false;
    }

    private sealed class DevLogger(LapisDevLog log, string source, DevLogCategory category, LogLevel minimum) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            string message;

            try
            {
                message = formatter(state, exception);
            }
            catch
            {
                return;
            }

            var tagged = category;

            if (TryReadTag(message, out var tag, out var rest))
            {
                tagged = tag;
                message = rest;
            }

            if (exception != null)
                message += $" ({exception.GetType().Name}: {exception.Message})";

            var shortSource = source[(source.LastIndexOf('.') + 1)..];

            log.Add(new DevLogEntry(DateTime.UtcNow, logLevel, tagged, shortSource, message));
        }
    }
}
