using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public class CompanyService(
        DatabaseContext dbContext,
        ILogger<CompanyService> logger) : BaseDatabaseService<Company>(dbContext, logger)
    {
    }
}
