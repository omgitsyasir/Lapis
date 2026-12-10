using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class CustomFieldExporter(
    ManifestMapper manifestMapper,
    GameCustomFieldService gameCustomFieldService) : BaseExporter<GameCustomField, Data.Models.GameCustomField>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.GameCustomField record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.CustomField,
            Name = record.Name,
        };
    }

    public override bool CanExport(GameCustomField record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<GameCustomField> ExportAsync(Guid id)
    {
        return await gameCustomFieldService.GetAsync(id, manifestMapper.ProjectToManifestGameCustomField);
    }
} 