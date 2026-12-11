using System.Linq;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.Launching;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Records.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Records;

public static class RecordsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="LapisRecordsContext"/> (a factory, on <c>records.db</c> in the Lapis data folder, or
    /// <paramref name="path"/>), <see cref="GameRecordStore"/>, the catalog (<see cref="ICatalogService"/>,
    /// <see cref="IGameMetadataStore"/>), transfer jobs (<see cref="ITransferJobStore"/>) and the one-time
    /// <see cref="LegacyDatabaseImporter"/>.
    /// </summary>
    /// <remarks>
    /// EF's registration also offers these options as the non-generic <see cref="DbContextOptions"/>; that
    /// registration is put back as it was, so no other context picks up records.db's options by accident.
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
        services.AddSingleton<LegacyDatabaseImporter>();
        services.AddSingleton<RecordCatalogService>();
        services.AddSingleton<ICatalogService>(sp => sp.GetRequiredService<RecordCatalogService>());
        services.AddSingleton<IGameMetadataStore>(sp => sp.GetRequiredService<RecordCatalogService>());
        services.AddSingleton<TransferJobStore>();
        services.AddSingleton<ITransferJobStore>(sp => sp.GetRequiredService<TransferJobStore>());
        services.AddSingleton<GameRecordRegistrar>();
        services.AddSingleton<IGameRecordRegistrar>(sp => sp.GetRequiredService<GameRecordRegistrar>());
        services.AddSingleton<IPlayTracker, RecordPlayTracker>();
        services.AddSingleton<ISaveLineageStore, SaveLineageStore>();
        services.AddSingleton<ISavePathSource, RecordSavePathSource>();
        services.AddSingleton<IExtensionStateStore, ExtensionStateStore>();

        return services;
    }
}
