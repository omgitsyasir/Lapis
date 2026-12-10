using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Records;

public static class RecordsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="LapisRecordsContext"/> (a factory, on <c>records.db</c> in the Lapis data folder, or
    /// <paramref name="path"/>), <see cref="GameRecordStore"/> and <see cref="LegacyGameAdopter"/>.
    /// </summary>
    public static IServiceCollection AddLapisRecords(this IServiceCollection services, string? path = null)
    {
        services.AddDbContextFactory<LapisRecordsContext>(options =>
            options.UseSqlite(LapisRecordsContext.ConnectionString(path ?? LapisRecordsContext.DefaultPath)));
        services.AddSingleton<GameRecordStore>();
        services.AddSingleton<LegacyGameAdopter>();

        return services;
    }
}
