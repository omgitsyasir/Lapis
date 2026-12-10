using CoreRCON;
using Lapis.SDK.Enums;
using Lapis.Server.Data;
using Lapis.Server.Data.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ZiggyCreatures.Caching.Fusion;

namespace Lapis.Server.Services
{
    public sealed class ServerHttpPathService(
        ILogger<ServerHttpPathService> logger,
        SettingsProvider<Settings.Settings> settingsProvider,
        IFusionCache cache,
        IHttpContextAccessor httpContextAccessor,
        IDbContextFactory<DatabaseContext> contextFactory) : BaseDatabaseService<ServerHttpPath>(logger, settingsProvider, cache, httpContextAccessor, contextFactory)
    {
        public override async Task<ServerHttpPath> AddAsync(ServerHttpPath entity)
        {
            return await base.AddAsync(entity, async context =>
            {
                await context.UpdateRelationshipAsync(sc => sc.Server);
            });
        }

        public override async Task<ServerHttpPath> UpdateAsync(ServerHttpPath entity)
        {
            return await base.UpdateAsync(entity, async context =>
            {
                await context.UpdateRelationshipAsync(sc => sc.Server);
            });
        }
    }
}
