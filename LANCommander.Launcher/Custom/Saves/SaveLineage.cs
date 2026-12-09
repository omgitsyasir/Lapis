using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Saves;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Saves;

/// <summary>
/// Which cloud save is on this computer, per server and game, kept in <c>lapis.db</c>: the save this launcher
/// last uploaded or downloaded (the server names it in <see cref="LapisSaveHeaders.SaveId"/>). The Saves
/// section marks it ON DEVICE, and the next upload names it as its parent. Also holds a rollback the Saves
/// section has armed for a game's next upload.
/// </summary>
public sealed class SaveLineage(LapisStore store, LapisCapabilityService capabilities, ILogger<SaveLineage>? logger = null)
{
    private static readonly TimeSpan RollbackLifetime = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid, (Guid Parent, DateTime ArmedAt)> _rollbacks = new();

    /// <summary>Raised with the game's id when its ON DEVICE save changes.</summary>
    public event Action<Guid>? Changed;

    public Guid? GetOnDevice(Guid gameId)
    {
        try
        {
            return Guid.TryParse(store.Get(Key(gameId)), out var id) ? id : null;
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "[Sync] Couldn't read the save on this device for {GameId}", gameId);
            return null;
        }
    }

    public void SetOnDevice(Guid gameId, Guid saveId)
    {
        if (gameId == Guid.Empty || saveId == Guid.Empty || GetOnDevice(gameId) == saveId)
            return;

        try
        {
            store.Set(Key(gameId), saveId.ToString());
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "[Sync] Couldn't record the save on this device for {GameId}", gameId);
            return;
        }

        Changed?.Invoke(gameId);
    }

    /// <summary>The game's next upload rolls back to <paramref name="parentSaveId"/>: newer saves get debranched.</summary>
    public void ArmRollback(Guid gameId, Guid parentSaveId) => _rollbacks[gameId] = (parentSaveId, DateTime.UtcNow);

    public void DisarmRollback(Guid gameId) => _rollbacks.TryRemove(gameId, out _);

    /// <summary>Takes an armed rollback (once); one older than ten minutes has lapsed.</summary>
    public bool TakeRollback(Guid gameId, out Guid parentSaveId)
    {
        parentSaveId = Guid.Empty;

        if (!_rollbacks.TryRemove(gameId, out var armed) || DateTime.UtcNow - armed.ArmedAt > RollbackLifetime)
            return false;

        parentSaveId = armed.Parent;
        return true;
    }

    private string Key(Guid gameId) => $"save-on-device:{capabilities.ServerKey}:{gameId}";
}

/// <summary>What a save request is, from its path.</summary>
public enum SaveRouteKind
{
    None,

    /// <summary><c>POST /api/Saves/Game/{gameId}/Upload</c></summary>
    Upload,

    /// <summary><c>GET /api/Saves/Game/{gameId}/Latest/Download</c></summary>
    LatestDownload,
}

public static class SaveRoutes
{
    public static SaveRouteKind Parse(string? path, out Guid gameId)
    {
        gameId = Guid.Empty;

        if (string.IsNullOrEmpty(path))
            return SaveRouteKind.None;

        var parts = path.Trim('/').Split('/');

        if (parts.Length < 5 || !parts[0].Equals("api", StringComparison.OrdinalIgnoreCase) || !parts[1].Equals("Saves", StringComparison.OrdinalIgnoreCase)
            || !parts[2].Equals("Game", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(parts[3], out var id))
            return SaveRouteKind.None;

        if (parts.Length == 5 && parts[4].Equals("Upload", StringComparison.OrdinalIgnoreCase))
        {
            gameId = id;
            return SaveRouteKind.Upload;
        }

        if (parts.Length == 6 && parts[4].Equals("Latest", StringComparison.OrdinalIgnoreCase) && parts[5].Equals("Download", StringComparison.OrdinalIgnoreCase))
        {
            gameId = id;
            return SaveRouteKind.LatestDownload;
        }

        return SaveRouteKind.None;
    }
}

/// <summary>
/// On every save upload, names the save it builds on (<see cref="LapisSaveHeaders.ParentSaveId"/>, the ON DEVICE
/// save, or an armed rollback's target with <see cref="LapisSaveHeaders.Rollback"/>); on uploads and latest-save
/// downloads, records the save the server names as now on this device. A stock server ignores and sends no headers.
/// </summary>
public sealed class SaveLineageHandler(IServiceProvider services) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var kind = SaveRoutes.Parse(request.RequestUri?.AbsolutePath, out var gameId);
        var lineage = kind == SaveRouteKind.None ? null : services.GetService<SaveLineage>();

        if (lineage != null && kind == SaveRouteKind.Upload)
        {
            try
            {
                if (lineage.TakeRollback(gameId, out var rollbackTo))
                {
                    request.Headers.TryAddWithoutValidation(LapisSaveHeaders.ParentSaveId, rollbackTo.ToString());
                    request.Headers.TryAddWithoutValidation(LapisSaveHeaders.Rollback, "1");
                }
                else if (lineage.GetOnDevice(gameId) is { } parent)
                {
                    request.Headers.TryAddWithoutValidation(LapisSaveHeaders.ParentSaveId, parent.ToString());
                }
            }
            catch
            {
                // Never stop an upload over a header
            }
        }

        var response = await base.SendAsync(request, cancellationToken);

        if (lineage != null && response.IsSuccessStatusCode
            && response.Headers.TryGetValues(LapisSaveHeaders.SaveId, out var values)
            && Guid.TryParse(string.Join("", values), out var saveId))
            lineage.SetOnDevice(gameId, saveId);

        return response;
    }
}
