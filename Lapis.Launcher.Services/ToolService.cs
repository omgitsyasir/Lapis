using Lapis.Launcher.Legacy;
using Lapis.Launcher.Services.Catalog;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    /// <summary>A server's tools and their installs into games' folders (one per game), in <c>records.db</c>.</summary>
    public class ToolService(
        ILogger<ToolService> logger,
        LauncherGameStore store) : BaseService(logger)
    {
        public Task<Tool?> GetAsync(Guid id) => store.GetToolAsync(id);

        public async Task<bool> ExistsAsync(Guid id) => await store.GetToolAsync(id) != null;

        /// <summary>The install rows of every tool installed for the game, each with its <see cref="Tool"/>.</summary>
        public Task<List<GameTool>> GetInstalledToolsForGameAsync(Guid gameId) => store.ListToolInstallsAsync(gameId: gameId);

        /// <summary>The install rows of every game the tool is installed for.</summary>
        public Task<List<GameTool>> GetInstalledGameToolsAsync(Guid toolId) => store.ListToolInstallsAsync(toolId: toolId);

        public async Task<bool> IsToolInstalledForGameAsync(Guid gameId, Guid toolId)
            => (await store.ListToolInstallsAsync(gameId, toolId)).Count > 0;

        /// <summary>Records that a tool has been installed for a game.</summary>
        public Task SetToolInstalledAsync(Guid gameId, Guid toolId, string installDirectory, string version)
            => store.SetToolInstallAsync(gameId, toolId, true, installDirectory, version);

        /// <summary>Clears a tool's install for one game; other games keep theirs.</summary>
        public Task SetToolUninstalledAsync(Guid gameId, Guid toolId)
            => store.SetToolInstallAsync(gameId, toolId, false, null, null);
    }
}
