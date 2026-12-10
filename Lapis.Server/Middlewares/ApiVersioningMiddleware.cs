using Lapis.Server.Services.Abstractions;

namespace Lapis.Server
{
    public class ApiVersioningMiddleware(RequestDelegate next)
    {
        public async Task InvokeAsync(HttpContext context)
        {
            var versionProvider = context.RequestServices.GetService<IVersionProvider>();
            var headers = context.Response.Headers;

            headers.Append("X-API-Version", Lapis.Custom.Contracts.LapisVersionInfo.ApiVersion); // CUSTOM: API compatibility version, apart from the assembly version (Lapis.Version.props)

            await next(context);
        }
    }
}
