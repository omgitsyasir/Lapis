using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public class PlatformService(
        ILogger<PlatformService> logger,
        DatabaseContext dbContext) : BaseDatabaseService<Platform>(dbContext, logger)
    {
    }
}
