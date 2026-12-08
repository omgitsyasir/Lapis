using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Developer;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges.Transports;

/// <summary>
/// Watches a file the game writes (an emulator's <c>achievements.json</c>, an INI of unlocks, a status file)
/// and hands its whole content to the host each time it changes; the host works out what's new. The path
/// may use <c>*</c> within a segment and <c>**</c> for any number of folders, e.g.
/// <c>{installDir}/saves/*/achievements.json</c>. Files there when the game starts are read once as initial
/// state. A slow poll backs up the file system watcher, which can miss writes on some file systems.
/// </summary>
public sealed class FileWatchBridge(ILogger<FileWatchBridge> logger, LapisDevTrace? trace = null) : TransportBridge
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    public override BridgeTransportMode Mode => BridgeTransportMode.FileWatch;

    public override string Description => "Reads a file the game writes, each time it changes.";

    public override async Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken)
    {
        var endpoint = ResolveEndpoint(context, "");

        if (string.IsNullOrWhiteSpace(endpoint))
            throw new InvalidOperationException("A file watch bridge needs a file path as its endpoint.");

        var pattern = new WatchPattern(endpoint);
        var watcher = new Watcher(pattern, context, logger, trace);

        await watcher.StartAsync();

        logger.LogInformation("Bridge watching {Path} for game {GameId}", pattern.Display, context.GameId);

        if (trace?.IsVerbose == true)
            trace.Bridge(Directory.Exists(pattern.Root)
                ? $"File watch on {pattern.Display} (folder {pattern.Root}{(pattern.Recursive ? ", recursive" : "")})"
                : $"File watch on {pattern.Display}: folder {pattern.Root} not found yet; polling until it appears");

        return watcher;
    }

    /// <summary>A path with wildcards, split into the folder to watch and a matcher for full paths.</summary>
    public sealed class WatchPattern
    {
        public WatchPattern(string path)
        {
            var full = Path.GetFullPath(path.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
            var segments = full.Split(Path.DirectorySeparatorChar);
            var firstWildcard = Array.FindIndex(segments, s => s.Contains('*') || s.Contains('?'));

            Display = full;

            HasWildcards = firstWildcard >= 0;

            if (firstWildcard < 0)
            {
                Root = Path.GetDirectoryName(full)!;
                Recursive = false;
            }
            else
            {
                Root = string.Join(Path.DirectorySeparatorChar, segments.Take(firstWildcard));

                if (Root.Length == 0 || Root.EndsWith(':'))
                    Root += Path.DirectorySeparatorChar;

                // A wildcard only in the file name stays in one folder
                Recursive = firstWildcard < segments.Length - 1;
            }

            var separator = Regex.Escape(Path.DirectorySeparatorChar.ToString());
            var regex = new System.Text.StringBuilder("^");

            for (var i = 0; i < segments.Length; i++)
            {
                var last = i == segments.Length - 1;

                if (segments[i] == "**" && !last)
                {
                    // Zero or more folders, each with its separator
                    regex.Append("(?:.*").Append(separator).Append(")?");
                    continue;
                }

                regex.Append(segments[i] == "**"
                    ? ".*"
                    : Regex.Escape(segments[i]).Replace(@"\*", "[^" + separator + "]*").Replace(@"\?", "[^" + separator + "]"));

                if (!last)
                    regex.Append(separator);
            }

            regex.Append('$');
            Matcher = new Regex(regex.ToString(), OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
        }

        /// <summary>The deepest folder without wildcards.</summary>
        public string Root { get; }

        /// <summary>Whether matches can be in folders under <see cref="Root"/>.</summary>
        public bool Recursive { get; }

        public string Display { get; }

        public bool HasWildcards { get; }

        public Regex Matcher { get; }

        public bool IsMatch(string path) => Matcher.IsMatch(Path.GetFullPath(path));

        /// <summary>The matching files that exist now.</summary>
        public IEnumerable<string> FindExisting()
        {
            if (!HasWildcards)
                return File.Exists(Display) ? [Display] : [];

            if (!Directory.Exists(Root))
                return [];

            try
            {
                return Directory
                    .EnumerateFiles(Root, "*", new EnumerationOptions { RecurseSubdirectories = Recursive, IgnoreInaccessible = true, MaxRecursionDepth = 8 })
                    .Where(IsMatch)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    private sealed class Watcher(WatchPattern pattern, GameBridgeContext context, ILogger logger, LapisDevTrace? trace) : IGameBridgeSession
    {
        private readonly ConcurrentDictionary<string, DateTime> _lastWrite = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _cancellation = new();
        private FileSystemWatcher? _watcher;
        private Timer? _poll;

        public string Endpoint => pattern.Display;

        public async Task StartAsync()
        {
            var existing = pattern.FindExisting().ToList();

            if (existing.Count == 0)
                trace?.Bridge($"File not found: nothing matches {pattern.Display} yet");

            foreach (var file in existing)
                await ReadAsync(file, initial: true);

            TryWatch();

            _poll = new Timer(_ => Poll(), null, PollInterval, PollInterval);
        }

        /// <summary>Watches the root once it exists; a game often creates its save folder on first run.</summary>
        private void TryWatch()
        {
            if (_watcher != null || !Directory.Exists(pattern.Root))
                return;

            try
            {
                var watcher = new FileSystemWatcher(pattern.Root)
                {
                    IncludeSubdirectories = pattern.Recursive,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                };

                watcher.Changed += OnChanged;
                watcher.Created += OnChanged;
                watcher.Renamed += (_, e) => Schedule(e.FullPath);
                watcher.Error += (_, e) => logger.LogDebug(e.GetException(), "File watch on {Root} overflowed; the poll will catch up", pattern.Root);
                watcher.EnableRaisingEvents = true;

                _watcher = watcher;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
            {
                logger.LogDebug(ex, "Can't watch {Root}; polling it instead", pattern.Root);
            }
        }

        private void OnChanged(object sender, FileSystemEventArgs e) => Schedule(e.FullPath);

        private void Poll()
        {
            if (_cancellation.IsCancellationRequested)
                return;

            TryWatch();

            foreach (var file in pattern.FindExisting())
            {
                var written = SafeLastWrite(file);

                if (!_lastWrite.TryGetValue(file, out var seen) || written > seen)
                    Schedule(file);
            }
        }

        /// <summary>Games write in several steps; read once the writes settle.</summary>
        private void Schedule(string path)
        {
            if (_cancellation.IsCancellationRequested || !pattern.IsMatch(path))
                return;

            var debounce = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);

            if (_pending.TryRemove(path, out var previous))
                previous.Cancel();

            _pending[path] = debounce;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(Debounce, debounce.Token);
                    _pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(path, debounce));
                    await ReadAsync(path, initial: false);
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    debounce.Dispose();
                }
            });
        }

        private async Task ReadAsync(string path, bool initial)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var written = SafeLastWrite(path);

                    string text;

                    await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                        text = await reader.ReadToEndAsync(_cancellation.Token);

                    _lastWrite[path] = written;

                    trace?.Bridge($"Scanned {path} ({text.Length} characters, written {written:u}){(initial ? " as initial state" : "")}");

                    if (!string.IsNullOrWhiteSpace(text))
                        await context.OnPayload(new BridgePayload(text, initial, path));

                    return;
                }
                catch (FileNotFoundException)
                {
                    trace?.Bridge($"File not found: {path} went away before it could be read");
                    return;
                }
                catch (IOException)
                {
                    // Still being written
                    await Task.Delay(200 * (attempt + 1), _cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Couldn't handle {Path}", path);
                    return;
                }
            }
        }

        private static DateTime SafeLastWrite(string path)
        {
            try
            {
                return File.GetLastWriteTimeUtc(path);
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        public ValueTask DisposeAsync()
        {
            _cancellation.Cancel();
            _poll?.Dispose();
            _watcher?.Dispose();

            foreach (var pending in _pending.Values)
            {
                try
                {
                    pending.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
