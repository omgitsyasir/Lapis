using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    public abstract class BaseService
    {
        protected readonly ILogger Logger;

        protected BaseService(ILogger logger)
        {
            Logger = logger;
        }
    }
}
