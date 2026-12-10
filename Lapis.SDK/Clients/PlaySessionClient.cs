using Lapis.SDK.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Lapis.SDK.Factories;

namespace Lapis.SDK.Services
{
    public class PlaySessionClient(ApiRequestFactory apiRequestFactory)
    {
        public async Task<IEnumerable<EntityReference>> GetAsync()
        {
            return await apiRequestFactory
                .Create()
                .UseAuthenticationToken()
                .UseVersioning()
                .UseRoute("/api/PlaySessions")
                .GetAsync<IEnumerable<EntityReference>>();
        }

        public async Task<IEnumerable<PlaySession>> GetAsync(Guid gameId)
        {
            return await apiRequestFactory
                .Create()
                .UseAuthenticationToken()
                .UseVersioning()
                .UseRoute($"/api/PlaySessions/{gameId}")
                .GetAsync<IEnumerable<PlaySession>>();
        }
    }
}
