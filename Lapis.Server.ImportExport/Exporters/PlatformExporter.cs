using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class PlatformExporter(ManifestMapper manifestMapper, PlatformService platformService) : BaseExporter<Platform, Data.Models.Platform>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Platform record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.Platform,
            Name = record.Name,
        };
    }

    public override bool CanExport(Platform record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<Platform> ExportAsync(Guid id)
    {
        return await platformService.GetAsync(id, manifestMapper.ProjectToManifestPlatform);
    }
} 