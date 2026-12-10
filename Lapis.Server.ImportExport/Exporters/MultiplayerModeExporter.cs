using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class MultiplayerModeExporter(
    ManifestMapper manifestMapper,
    MultiplayerModeService multiplayerModeService) : BaseExporter<MultiplayerMode, Data.Models.MultiplayerMode>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.MultiplayerMode record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.MultiplayerMode,
            Name = String.IsNullOrWhiteSpace(record.Description) ? record.Type.ToString() : $"{record.Type} - {record.Description}",
        };
    }

    public override bool CanExport(MultiplayerMode record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<MultiplayerMode> ExportAsync(Guid id)
    {
        return await multiplayerModeService.GetAsync(id, manifestMapper.ProjectToManifestMultiplayerMode);
    }
} 