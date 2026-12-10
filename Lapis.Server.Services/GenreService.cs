using Lapis.Server.Data;
using Lapis.Server.Data.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZiggyCreatures.Caching.Fusion;
using Lapis.Server.Services.Extensions;

namespace Lapis.Server.Services
{
    public sealed class GenreService(
        ILogger<GenreService> logger,
        SettingsProvider<Settings.Settings> settingsProvider,
        IFusionCache cache,
        IHttpContextAccessor httpContextAccessor,
        IDbContextFactory<DatabaseContext> contextFactory) : BaseDatabaseService<Genre>(logger, settingsProvider, cache, httpContextAccessor, contextFactory)
    {
        public override async Task<Genre> AddAsync(Genre entity)
        {
            await cache.ExpireGameCacheAsync();

            return await base.AddAsync(entity, async context =>
            {
                await context.UpdateRelationshipAsync(g => g.Games);
            });
        }

        public override async Task<Genre> UpdateAsync(Genre entity)
        {
            await cache.ExpireGameCacheAsync();

            return await base.UpdateAsync(entity, async context =>
            {
                await context.UpdateRelationshipAsync(g => g.Games);
            });
        }

        public override async Task DeleteAsync(Genre entity)
        {
            await cache.ExpireGameCacheAsync();

            await base.DeleteAsync(entity);
        }
    }
}
