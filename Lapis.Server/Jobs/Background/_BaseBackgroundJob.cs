using Lapis.Server.Services;

namespace Lapis.Server.Jobs.Background
{
    public abstract class BaseBackgroundJob
    {
        private readonly ILogger Logger;

        public BaseBackgroundJob(ILogger logger)
        {
            Logger = logger;
        }

        public abstract Task ExecuteAsync();
    }
}
