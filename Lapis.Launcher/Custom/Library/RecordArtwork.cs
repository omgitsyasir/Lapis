using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Custom.Discover;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK;
using Lapis.SDK.Enums;
using Media = Lapis.SDK.Models.Media;
using MediaType = Lapis.SDK.Enums.MediaType;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// Artwork for games no server holds (cover, hero, logo), kept on disk so the library and the game page never need
/// a CDN for them. Files sit in the launcher's media folder as <c>{fileId}-{Crc}</c>, the name upstream's
/// <c>MediaClient.GetLocalPath</c> gives a <see cref="Media"/>, with a file id derived from the canonical id and the
/// kind (<see cref="FileId"/>), so the game page's own media code finds them through <see cref="MediaFor"/>. Keyed by
/// canonical id (aliases too), so art fetched before a record exists (a Discover download) is found once it does.
/// With a catalog, the files are also recorded as the record's artwork in records.db, beside the store page's
/// metadata (description, credits, genres, release date, DRM and account notices, screenshots), so a game from Steam
/// opens complete offline.
/// </summary>
public sealed class RecordArtwork(
    IHttpClientFactory http,
    Func<string> storageFolder,
    SteamStore? store = null,
    ILogger<RecordArtwork>? logger = null,
    ICatalogService? catalog = null,
    IGameMetadataStore? metadataStore = null)
{
    /// <summary>The <see cref="Media.Crc32"/> every cached file carries: not a checksum, just Lapis's marker.</summary>
    public const string Crc = "lapisart";

    /// <summary>The kinds cached, in the order they're fetched.</summary>
    public static readonly IReadOnlyList<MediaType> Kinds = [MediaType.Cover, MediaType.Background, MediaType.Logo];

    private readonly ConcurrentDictionary<int, byte> _tried = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Raised after new artwork is saved; on a background thread.</summary>
    public event Action? Changed;

    /// <summary>The stable file id of one kind of artwork for a canonical id.</summary>
    public static Guid FileId(string canonicalId, MediaType type)
        => new(MD5.HashData(Encoding.UTF8.GetBytes($"lapis-art:{canonicalId.ToLowerInvariant()}:{type}")));

    public string PathFor(string canonicalId, MediaType type)
        => Path.Combine(storageFolder(), $"{FileId(canonicalId, type)}-{Crc}");

    /// <summary>The saved file of <paramref name="type"/> for a canonical id, if any.</summary>
    public string? FindFor(string canonicalId, MediaType type)
        => PathFor(canonicalId, type) is var path && File.Exists(path) ? path : null;

    /// <summary>The saved file of <paramref name="type"/> for the record (its canonical id, then its aliases), if any.</summary>
    public string? Find(GameRecord record, MediaType type)
    {
        foreach (var id in Ids(record))
        {
            var path = PathFor(id, type);

            if (File.Exists(path))
                return path;
        }

        return null;
    }

    /// <summary>Media entries for the record's saved artwork, which upstream's media code resolves to the files.</summary>
    public IReadOnlyList<Media> MediaFor(GameRecord record)
    {
        var media = new List<Media>();

        foreach (var type in Kinds)
        {
            foreach (var id in Ids(record))
            {
                if (!File.Exists(PathFor(id, type)))
                    continue;

                var fileId = FileId(id, type);

                media.Add(new Media
                {
                    Id = fileId,
                    FileId = fileId,
                    Crc32 = Crc,
                    Type = type,
                    Name = type.ToString(),
                    MimeType = type == MediaType.Logo ? "image/png" : "image/jpeg",
                });

                break;
            }
        }

        return media;
    }

    /// <summary>
    /// Saves a Steam game's cover, hero and logo under <c>steam:{appId}</c> (skipping kinds already saved), from
    /// <paramref name="item"/>'s asset paths when known, else Valve's fixed file names. Never throws.
    /// </summary>
    public async Task<bool> CacheSteamAsync(int appId, DiscoverItem? item = null, CancellationToken cancellationToken = default)
    {
        if (appId <= 0)
            return false;

        item ??= new DiscoverItem(appId, "");

        var canonicalId = GameIdentity.ForSteam(appId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToString();
        var saved = false;

        foreach (var (type, url) in new[] { (MediaType.Cover, item.CoverUrl), (MediaType.Background, item.HeroUrl), (MediaType.Logo, item.LogoUrl) })
        {
            var path = PathFor(canonicalId, type);

            if (File.Exists(path))
                continue;

            if (await DownloadAsync(url, path, cancellationToken))
                saved = true;
            else if (type == MediaType.Cover && await DownloadAsync(item.HeaderUrl, path, cancellationToken))
                saved = true; // A landscape header beats no cover
        }

        var recorded = await CacheMetadataAsync(appId, cancellationToken);

        if (saved || recorded)
            RaiseChanged();

        return saved;
    }

    /// <summary>
    /// Caches a Steam game's artwork and store page like <see cref="BackfillAsync"/> does for a record-only game, for
    /// one game now (a transfer's pipeline): the store's own asset paths when it can be reached. Never throws;
    /// false when nothing new was saved.
    /// </summary>
    public async Task<bool> EnsureSteamAsync(int appId, CancellationToken cancellationToken = default)
    {
        DiscoverItem? item = null;

        try
        {
            if (store != null)
                item = (await store.ItemsAsync([appId], cancellationToken)).GetValueOrDefault(appId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogDebug(ex, "[Library] Steam's store item for {AppId} couldn't be read", appId);
        }

        return await CacheSteamAsync(appId, item, cancellationToken);
    }

    /// <summary>
    /// Records a Steam game's store page and saved artwork in its record (when there's one): metadata fills gaps,
    /// never overwriting a server's. Never throws; false when nothing was recorded.
    /// </summary>
    public async Task<bool> CacheMetadataAsync(int appId, CancellationToken cancellationToken = default)
    {
        if (appId <= 0 || catalog == null || metadataStore == null)
            return false;

        try
        {
            var key = CatalogKey.ForSteam(appId);

            if (await catalog.ResolveAsync(key, cancellationToken) is not { HasRecord: true } game)
                return false;

            var images = new List<ArtworkImage>();

            foreach (var (type, kind) in new[] { (MediaType.Cover, ArtworkKind.Poster), (MediaType.Background, ArtworkKind.Hero), (MediaType.Logo, ArtworkKind.Logo) })
            {
                if (FindFor(key.ToString(), type) is { } path)
                    images.Add(new ArtworkImage(kind, path));
            }

            var metadata = GameMetadata.Empty;

            if (store != null && (game.Metadata.IsEmpty || game.Metadata.Source == SteamMetadata.Source || game.Metadata.Description == null)
                && await store.DetailsAsync(appId, cancellationToken) is { } details)
            {
                metadata = SteamMetadata.From(details, DateTime.UtcNow);
                images.AddRange(SteamMetadata.Screenshots(details));
            }

            if (metadata.IsEmpty && images.Count == 0)
                return false;

            return await metadataStore.SaveAsync(game.Id, metadata with { Source = metadata.Source ?? SteamMetadata.Source }, images, replace: false, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogDebug(ex, "[Library] Steam metadata for {AppId} couldn't be recorded", appId);
            return false;
        }
    }

    /// <summary>
    /// Fetches artwork for record-only games with a Steam id and no saved cover, once per id per session (a
    /// game Steam has no art for isn't asked again). Run after each library sync.
    /// </summary>
    public async Task BackfillAsync(IEnumerable<GameRecord> records, CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken))
            return;

        try
        {
            var wanted = records
                .Where(r => RecordLibrary.IsRecordOnly(r) && (Find(r, MediaType.Cover) == null || r.Metadata?.Description == null || r.Artwork.Count == 0))
                .Select(r => DiscoverLibrary.SteamAppId(r.CanonicalId))
                .OfType<int>()
                .Where(id => _tried.TryAdd(id, 0))
                .ToList();

            if (wanted.Count == 0)
                return;

            var items = store != null ? await store.ItemsAsync(wanted, cancellationToken) : new Dictionary<int, DiscoverItem>();

            foreach (var appId in wanted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await CacheSteamAsync(appId, items.GetValueOrDefault(appId), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Library] Artwork couldn't be fetched");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IEnumerable<string> Ids(GameRecord record)
        => new[] { record.CanonicalId }.Concat(record.Aliases.Select(a => a.CanonicalId)).Where(id => !string.IsNullOrEmpty(id));

    private async Task<bool> DownloadAsync(string url, string path, CancellationToken cancellationToken)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            using var client = http.CreateClient(SteamStore.ClientName);
            client.Timeout = TimeSpan.FromSeconds(20);

            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            // Valve's CDN answers a missing asset with an error, but a proxy may send a page: images only
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
                return false;

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            await using (var file = File.Create(temp))
                await response.Content.CopyToAsync(file, cancellationToken);

            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger?.LogDebug(ex, "[Library] {Url} couldn't be saved", url);
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
                // Left for the next attempt to overwrite
            }
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "[Library] An artwork listener failed");
        }
    }
}
