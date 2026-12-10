using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public class CollectionService : BaseDatabaseService<Collection>
    {
        public CollectionService(DatabaseContext dbContext, ILogger<CollectionService> logger) : base(dbContext, logger)
        {
        }
    }
}
