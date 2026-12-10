using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public class RedistributableService(
        ILogger<RedistributableService> logger,
        DatabaseContext dbContext) : BaseDatabaseService<Redistributable>(dbContext, logger)
    {
    }
}
