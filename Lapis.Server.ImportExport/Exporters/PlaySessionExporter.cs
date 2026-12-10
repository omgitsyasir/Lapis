using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class PlaySessionExporter(ManifestMapper manifestMapper, PlaySessionService playSessionService) : BaseExporter<PlaySession, Data.Models.PlaySession>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.PlaySession record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.PlaySession,
            Name = $"{record.User} - {record.Start}-{record.End}",
        };
    }

    public override bool CanExport(PlaySession record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<PlaySession> ExportAsync(Guid id)
    {
        return await playSessionService.GetAsync(id, manifestMapper.ProjectToManifestPlaySession);
    }
} 