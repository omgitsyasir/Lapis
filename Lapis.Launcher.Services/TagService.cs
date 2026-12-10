using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public class TagService(
        DatabaseContext dbContext,
        ILogger<TagService> logger) : BaseDatabaseService<Tag>(dbContext, logger)
    {
    }
}
