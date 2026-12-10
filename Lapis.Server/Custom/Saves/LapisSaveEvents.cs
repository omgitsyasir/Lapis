using Lapis.Custom.Contracts.Saves;
using Lapis.SDK.Plugins;
using Lapis.Server.Plugins;
using Lapis.Server.Services;

namespace Lapis.Server.Custom.Saves;

/// <summary>
/// Follows upstream's save uploads and play session starts (plugin events, published inside the request
/// that caused them) to record the launcher's device and the save's parent from the request's Lapis
/// headers. Never throws into the publisher: upstream's upload has already succeeded.
/// </summary>
internal sealed class LapisSaveEvents(
    IPluginEventBus events,
    IHttpContextAccessor httpContextAccessor,
    IServiceScopeFactory scopeFactory,
    ILogger<LapisSaveEvents> logger) : IHostedService
{
    // Swapped whole, never changed in place: the host can be stopped twice at once (WebApplicationFactory
    // stops it while Program's app.Run() does the same), and a List cleared under a foreach throws.
    IDisposable[] _subscriptions = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        IDisposable[] subscriptions =
        [
            events.Subscribe<SaveUploadedEvent>((e, ct) =>
                RunAsync("record save upload", e.SaveId, service => service.RecordUploadAsync(e.SaveId, e.GameId, e.UserId, httpContextAccessor.HttpContext, ct))),
            events.Subscribe<PlaySessionStartedEvent>((e, ct) =>
                RunAsync("record play session device", e.SessionId, service => service.RecordPlaySessionAsync(e.SessionId, e.UserId, httpContextAccessor.HttpContext, ct))),
        ];

        foreach (var previous in Interlocked.Exchange(ref _subscriptions, subscriptions))
            previous.Dispose();

        return Task.CompletedTask;
    }

    async Task RunAsync(string what, Guid id, Func<LapisSaveService, Task> action)
    {
        try
        {
            if (!Data.LapisDatabase.IsConfigured)
                return;

            await using var scope = scopeFactory.CreateAsyncScope();
            await action(scope.ServiceProvider.GetRequiredService<LapisSaveService>());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not {What} ({Id})", what, id);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var subscription in Interlocked.Exchange(ref _subscriptions, []))
            subscription.Dispose();

        return Task.CompletedTask;
    }
}

/// <summary>
/// Adds <see cref="LapisSaveHeaders.SaveId"/> to upstream's latest-save download
/// (<c>GET /api/Saves/Game/{gameId}/Latest/Download</c>), so a launcher knows which save it restored.
/// Set as the response starts, after authentication has run.
/// </summary>
internal sealed class LapisSaveHeaderStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (HttpMethods.IsGet(context.Request.Method) && TryGetLatestDownloadGameId(context.Request.Path, out var gameId))
            {
                context.Response.OnStarting(async () =>
                {
                    try
                    {
                        if (context.Response.StatusCode != StatusCodes.Status200OK || context.User.Identity?.Name is not { } userName
                            || !Data.LapisDatabase.IsConfigured)
                            return;

                        var user = await context.RequestServices.GetRequiredService<UserService>().GetAsync(userName);

                        if (user != null && await context.RequestServices.GetRequiredService<LapisSaveService>().GetLatestSaveIdAsync(user.Id, gameId) is { } saveId)
                            context.Response.Headers[LapisSaveHeaders.SaveId] = saveId.ToString();
                    }
                    catch (Exception ex)
                    {
                        context.RequestServices.GetService<ILogger<LapisSaveHeaderStartupFilter>>()?.LogDebug(ex, "Could not name the latest save of game {GameId}", gameId);
                    }
                });
            }

            return nextMiddleware(context);
        });

        next(app);
    };

    /// <summary>Matches <c>/api/Saves/Game/{gameId}/Latest/Download</c>, ignoring case.</summary>
    internal static bool TryGetLatestDownloadGameId(PathString path, out Guid gameId)
    {
        gameId = Guid.Empty;
        var segments = (path.Value ?? "").Trim('/').Split('/');

        return segments.Length == 6
               && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
               && segments[1].Equals("Saves", StringComparison.OrdinalIgnoreCase)
               && segments[2].Equals("Game", StringComparison.OrdinalIgnoreCase)
               && Guid.TryParse(segments[3], out gameId)
               && segments[4].Equals("Latest", StringComparison.OrdinalIgnoreCase)
               && segments[5].Equals("Download", StringComparison.OrdinalIgnoreCase);
    }
}
