using Hangfire;
using Lapis.Server.Jobs.Background;

namespace Lapis.Server.Startup;

public static class Thumbnails
{
    public static WebApplication GenerateThumbnails(this WebApplication app)
    {
        //BackgroundJob.Enqueue<GenerateThumbnailsJob>(x => x.ExecuteAsync());

        return app;
    }
}