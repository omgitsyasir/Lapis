using Lapis.Launcher.Legacy;
using Lapis.Launcher.Services.Catalog;
using Lapis.SDK.Extensions;
using Lapis.SDK.Services;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    /// <summary>
    /// Play sessions, kept as the record's <c>LocalPlaySessions</c> in <c>records.db</c> (each ended one adds to
    /// its playtime), and reported to the server when connected.
    /// </summary>
    public class PlaySessionService(
        ILogger<PlaySessionService> logger,
        LauncherGameStore store,
        GameClient gameClient) : BaseService(logger)
    {
        public Task<PlaySession?> GetLatestSession(Guid gameId, Guid userId) => store.GetLatestSessionAsync(gameId, userId);

        public Task<List<PlaySession>> GetSessionsAsync(Guid gameId) => store.ListSessionsAsync(gameId);

        /// <param name="serverId">The game server the player is joining, when known.</param>
        /// <param name="alias">The name the player plays under.</param>
        public async Task StartSession(Guid gameId, Guid userId, Guid? serverId = null, string alias = null)
        {
            using (var op = Logger.BeginOperation("Starting game session"))
            {
                op.Enrich("GameId", gameId);
                op.Enrich("UserId", userId);

                try
                {
                    await store.StartSessionAsync(gameId, userId, deviceId: null);

                    await gameClient.StartedAsync(gameId, serverId, alias);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "An unknown error occurred while trying to start session recording for game with ID {GameId}", gameId);
                }

                op.Complete();
            }
        }

        public async Task EndSession(Guid gameId, Guid userId)
        {
            using (var op = Logger.BeginOperation("Ending game session"))
            {
                op.Enrich("GameId", gameId);
                op.Enrich("UserId", userId);

                try
                {
                    await store.EndSessionAsync(gameId, userId);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "An unknown error occurred while trying to end session recording for game with ID {GameId}", gameId);
                }
                finally
                {
                    await gameClient.StoppedAsync(gameId);
                }

                op.Complete();
            }
        }
    }
}
