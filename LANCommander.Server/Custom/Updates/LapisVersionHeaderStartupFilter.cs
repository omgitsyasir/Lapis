using LANCommander.Custom.Contracts;

namespace LANCommander.Server.Custom.Updates;

/// <summary>
/// Adds <see cref="LapisVersionInfo.VersionHeader"/> (<c>X-Lapis-Version: 0.1.0</c>) to every response,
/// beside upstream's <c>X-API-Version</c>, which keeps the LANCommander base version launchers check for
/// compatibility. Registered as a startup filter so no upstream pipeline code changes.
/// </summary>
internal sealed class LapisVersionHeaderStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Response.Headers[LapisVersionInfo.VersionHeader] = LapisVersionInfo.Version;
            return nextMiddleware(context);
        });

        next(app);
    };
}
