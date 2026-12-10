using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Records;

public static class RecordsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="LapisRecordsContext"/> (a factory, on <c>records.db</c> in the Lapis data folder, or
    /// <paramref name="path"/>), <see cref="GameRecordStore"/> and <see cref="LegacyGameAdopter"/>.
    /// </summary>
    /// <remarks>
    /// EF's registration also offers these options as the non-generic <see cref="DbContextOptions"/>, which the
    /// launcher's <c>DatabaseContext</c> (LANCommander.db) takes; that registration is put back as it was, so
    /// LANCommander.db never gets records.db's options.
    /// </remarks>
    public static IServiceCollection AddLapisRecords(this IServiceCollection services, string? path = null)
    {
        var untyped = services.Where(d => d.ServiceType == typeof(DbContextOptions)).ToList();

        services.AddDbContextFactory<LapisRecordsContext>(options =>
            options.UseSqlite(LapisRecordsContext.ConnectionString(path ?? LapisRecordsContext.DefaultPath)));

        foreach (var added in services.Where(d => d.ServiceType == typeof(DbContextOptions) && !untyped.Contains(d)).ToList())
            services.Remove(added);

        foreach (var kept in untyped.Where(d => !services.Contains(d)))
            services.Add(kept);
        services.AddSingleton<GameRecordStore>();
        services.AddSingleton<LegacyGameAdopter>();

        return services;
    }
}
