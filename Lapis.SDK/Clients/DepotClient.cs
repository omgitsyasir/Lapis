using Lapis.SDK.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Threading.Tasks;
using Lapis.SDK.Exceptions;
using Lapis.SDK.Factories;

namespace Lapis.SDK.Services
{
    public class DepotClient(
        ILogger<DepotClient> logger,
        ApiRequestFactory apiRequestFactory)
    {
        public async Task<DepotResults> GetAsync()
        {
            var results = await apiRequestFactory.Create()
                .UseAuthenticationToken()
                .UseVersioning()
                .UseRoute("/api/Depot")
                .GetAsync<DepotResults>();

            if (results == null)
            {
                logger?.LogDebug("Could not find any depot results");
                throw new DepotNoResultsException("Did not find any depot results");
            }

            return results;
        }

        public async Task<DepotGame> GetGameAsync(Guid gameId)
        {
            return await apiRequestFactory
                .Create()
                .UseAuthenticationToken()
                .UseVersioning()
                .UseRoute($"/api/Depot/Games/{gameId}")
                .GetAsync<DepotGame>();
        }
    }
}
