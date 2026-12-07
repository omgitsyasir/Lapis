using System.Text.RegularExpressions;
using LANCommander.SDK.Enums;
using LANCommander.Server.Data;
using LANCommander.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Steam;

/// <summary>
/// Plays linked Steam trailers (<see cref="SteamTrailerMode.Link"/>) without storing them: a Video media
/// record that has no file on the server and whose <c>SourceUrl</c> is on a Steam host answers
/// <c>GET /api/Media/{id}/Stream</c> and <c>/Download</c> with a redirect to Steam. The web UI's
/// <c>&lt;video&gt;</c> and the launcher's VLC player both follow it, so neither needs to know.
/// A video that has its file is served by upstream as before. Registered as a startup filter, so no
/// upstream endpoint changes.
/// </summary>
internal sealed partial class SteamLinkedMediaRedirect : IStartupFilter
{
    [GeneratedRegex(@"^/api/Media/(?<id>[0-9a-fA-F-]{36})/(?:Stream|Download)/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MediaPath();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                && MediaPath().Match(context.Request.Path.Value ?? "") is { Success: true } match
                && Guid.TryParse(match.Groups["id"].Value, out var id)
                && await FindLinkAsync(context.RequestServices, id, context.RequestAborted) is { } url)
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Redirect(url, permanent: false);
                return;
            }

            await nextMiddleware(context);
        });

        next(app);
    };

    static async Task<string?> FindLinkAsync(IServiceProvider services, Guid id, CancellationToken cancellationToken)
    {
        var factory = services.GetRequiredService<IDbContextFactory<DatabaseContext>>();

        await using var db = await factory.CreateDbContextAsync(cancellationToken);

        var media = await db.Set<LANCommander.Server.Data.Models.Media>().AsNoTracking()
            .Include(m => m.StorageLocation)
            .Where(m => m.Id == id && m.Type == MediaType.Video && m.SourceUrl != null)
            .FirstOrDefaultAsync(cancellationToken);

        if (media == null || !SteamStoreClient.IsSteamHost(media.SourceUrl))
            return null;

        try
        {
            if (media.StorageLocation != null && File.Exists(MediaService.GetMediaPath(media)))
                return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            // An unusable path means there's no file to serve
        }

        return media.SourceUrl;
    }
}
