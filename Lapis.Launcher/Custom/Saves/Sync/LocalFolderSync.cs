using Lapis.Launcher.Core.Saves;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Devices;
using Lapis.SDK;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Custom.Saves.Sync;

/// <summary>Where <see cref="LocalFolderSync"/> keeps snapshots, in <c>lapis.db</c> (<c>saves:local-folder</c>).</summary>
public sealed record LocalSaveFolderOptions
{
    public const int DefaultKeep = 20;

    public int SchemaVersion { get; init; } = 1;

    public bool Enabled { get; init; } = true;

    /// <summary>The folder; empty for <see cref="LocalSaveFolderSettings.DefaultRoot"/>. A synced or network folder shares saves between computers.</summary>
    public string? Root { get; init; }

    /// <summary>Snapshots kept per game; older ones are deleted after each new one.</summary>
    public int Keep { get; init; } = DefaultKeep;
}

public sealed class LocalSaveFolderSettings(LapisStore store, ILogger<LocalSaveFolderSettings>? logger = null)
{
    private const string Key = "saves:local-folder";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary><c>SaveBackups</c> in the Lapis data folder.</summary>
    public static string DefaultRoot => AppPaths.GetConfigPath("SaveBackups");

    public event System.Action? Changed;

    public LocalSaveFolderOptions Current
    {
        get
        {
            try
            {
                return store.Get(Key) is { } json ? JsonSerializer.Deserialize<LocalSaveFolderOptions>(json, Json) ?? new() : new();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "[Sync] The save folder settings couldn't be read; using the defaults");
                return new();
            }
        }
    }

    /// <summary>The folder in use: the chosen one, else <see cref="DefaultRoot"/>.</summary>
    public string Root => string.IsNullOrWhiteSpace(Current.Root) ? DefaultRoot : Current.Root!;

    public void Save(LocalSaveFolderOptions options)
    {
        var clean = options with
        {
            Root = string.IsNullOrWhiteSpace(options.Root) ? null : Path.TrimEndingDirectorySeparator(options.Root.Trim()),
            Keep = Math.Clamp(options.Keep, 1, 1000),
        };

        store.Set(Key, JsonSerializer.Serialize(clean, Json));
        Changed?.Invoke();
    }
}

/// <summary>
/// Save snapshots in a folder: <c>{root}/{canonical id}/{yyyyMMddTHHmmssfffZ}-{deviceId}.zip</c>, append-only
/// (written to a temporary file, then moved), newest by the name's time, the oldest past
/// <see cref="LocalSaveFolderOptions.Keep"/> deleted (never the newest). Pointing the root at a synced folder
/// (Syncthing, a NAS share) shares saves between computers with no server.
/// </summary>
public sealed class LocalFolderSync(LocalSaveFolderSettings settings, LapisDevice device, ILogger<LocalFolderSync>? logger = null) : ISaveSyncProvider
{
    public const string ProviderKey = "local-folder";

    private const string TimeFormat = "yyyyMMdd'T'HHmmssfff'Z'";

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public string Key => ProviderKey;

    public string DisplayName => "Save folder";

    public bool IsAvailable(SaveSyncTarget target)
    {
        if (!settings.Current.Enabled)
            return false;

        try
        {
            // A missing drive or share isn't an error, just unavailable; the default folder is made when needed
            var root = settings.Root;
            return string.IsNullOrWhiteSpace(settings.Current.Root) || Directory.Exists(root) || Directory.Exists(Path.GetDirectoryName(root));
        }
        catch
        {
            return false;
        }
    }

    public Task<SaveSnapshot?> GetLatestAsync(SaveSyncTarget target, CancellationToken cancellationToken)
        => Task.FromResult(List(target).FirstOrDefault());

    /// <summary>Every snapshot of the game, newest first.</summary>
    public IReadOnlyList<SaveSnapshot> List(SaveSyncTarget target)
    {
        var folder = GameFolder(target);

        if (!Directory.Exists(folder))
            return [];

        var snapshots = new List<SaveSnapshot>();

        foreach (var file in Directory.EnumerateFiles(folder, "*.zip"))
            if (Parse(file) is { } snapshot)
                snapshots.Add(snapshot);

        return snapshots.OrderByDescending(s => s.SavedOn).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList();
    }

    public async Task<bool> DownloadAsync(SaveSyncTarget target, SaveSnapshot snapshot, string destination, CancellationToken cancellationToken)
    {
        var source = Path.Combine(GameFolder(target), snapshot.Id);

        if (!File.Exists(source))
            return false;

        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using var output = File.Create(destination);
        await input.CopyToAsync(output, cancellationToken);

        return true;
    }

    public async Task<SaveSnapshot?> UploadAsync(SaveSyncTarget target, string archive, DateTime savedOn, CancellationToken cancellationToken)
    {
        var folder = GameFolder(target);
        Directory.CreateDirectory(folder);

        var name = $"{savedOn.ToUniversalTime().ToString(TimeFormat, CultureInfo.InvariantCulture)}-{device.DeviceId:D}.zip";
        var path = Path.Combine(folder, name);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            await using (var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var output = File.Create(temporary))
                await input.CopyToAsync(output, cancellationToken);

            // Append-only: a snapshot of the same name (the same millisecond) is never replaced
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        Prune(target);

        return Parse(path);
    }

    private string GameFolder(SaveSyncTarget target) => Path.Combine(settings.Root, target.FolderName);

    private void Prune(SaveSyncTarget target)
    {
        var keep = Math.Max(1, settings.Current.Keep);

        foreach (var old in List(target).Skip(keep))
        {
            try
            {
                File.Delete(Path.Combine(GameFolder(target), old.Id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "[Sync] Old snapshot {Snapshot} couldn't be deleted", old.Id);
            }
        }
    }

    /// <summary>A snapshot from its file name, or null for a file that isn't one.</summary>
    internal static SaveSnapshot? Parse(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var dash = name.IndexOf('-');
        var time = dash < 0 ? name : name[..dash];

        if (!DateTime.TryParseExact(time, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var savedOn))
            return null;

        long? size = null;

        try
        {
            size = new FileInfo(file).Length;
        }
        catch
        {
        }

        return new SaveSnapshot(ProviderKey, Path.GetFileName(file), DateTime.SpecifyKind(savedOn, DateTimeKind.Utc), dash < 0 ? null : name[(dash + 1)..], size);
    }
}
