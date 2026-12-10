using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class EngineExporter(
    ManifestMapper manifestMapper,
    EngineService engineService) : BaseExporter<Engine, Data.Models.Engine>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Engine record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.Engine,
            Name = record.Name,
        };
    }

    public override bool CanExport(Engine record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<Engine> ExportAsync(Guid id)
    {
        return await engineService.GetAsync(id, manifestMapper.ProjectToManifestEngine);
    }
} 