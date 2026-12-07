using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;

namespace LANCommander.Server.Custom.Steam;

/// <summary>
/// Steam as a source in the Media section's search (beside SteamGridDB and HQ), through upstream's
/// <see cref="IMediaGrabberExtension"/>: the store's library cover, hero, logo and header, its screenshots
/// and its trailers. Searches by title through the store search, or by a Steam AppID or store URL.
/// Picking a trailer here downloads it: Steam serves trailers as HLS now, so the download goes through
/// <see cref="SteamTrailerRemuxer"/> (needs ffmpeg). To stream one from Steam instead, use the game's
/// Lapis tab or the Steam media rows of the metadata lookup.
/// </summary>
public sealed class SteamMediaGrabber(SteamStoreClient store, SteamTrailerRemuxer remuxer) : IMediaGrabberExtension
{
    const int MaxApps = 5;

    public string Name => "Steam";

    public IReadOnlyCollection<MediaType> SupportedMediaTypes { get; } =
        [MediaType.Cover, MediaType.Background, MediaType.Logo, MediaType.Grid, MediaType.Screenshot, MediaType.Video];

    public async Task<IReadOnlyList<MediaGrabberItem>> SearchAsync(MediaType type, string keywords, int page, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(keywords))
            return [];

        IReadOnlyList<(string AppId, string Name)> apps;

        if (SteamStoreClient.ParseAppId(keywords) is { } appId)
        {
            var details = await store.GetAppDetailsAsync(appId, cancellationToken);
            apps = [(appId, details?.Name ?? $"App {appId}")];
        }
        else
        {
            apps = (await store.SearchAsync(keywords.Trim(), cancellationToken)).Take(MaxApps).Select(h => (h.AppId, h.Name)).ToList();
        }

        var perApp = await Task.WhenAll(apps.Select(async app =>
        {
            var assets = await store.GetMediaAsync(app.AppId, [type], cancellationToken);

            return assets
                .Where(a => a.Type == type)
                .Select(a => SteamTrailerRemuxer.IsHls(a.Url)
                    ? remuxer.GetRemuxUrl(a.Url) is { } remux ? a with { Url = remux, MimeType = "video/mp4", Resolution = "Best" } : null
                    : a)
                .OfType<SteamMediaAsset>()
                .Select((a, i) => new MediaGrabberItem
                {
                    Id = $"steam:{app.AppId}:{type}:{i}",
                    Type = type,
                    SourceUrl = a.Url,
                    ThumbnailUrl = a.ThumbnailUrl ?? a.Url,
                    MimeType = a.MimeType,
                    Group = $"{app.Name} (Steam {app.AppId})",
                    Name = a.Type == MediaType.Video ? $"{a.Name} ({a.Resolution})" : a.Label,
                    Resolution = a.Resolution,
                });
        }));

        return perApp.SelectMany(items => items).ToList();
    }
}
