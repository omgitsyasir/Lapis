using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public class MultiplayerModeService(
        ILogger<MultiplayerModeService> logger,
        DatabaseContext dbContext) : BaseDatabaseService<MultiplayerMode>(dbContext, logger)
    {
    }
}
