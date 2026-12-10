using Lapis.SDK.Enums;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;
using Action = Lapis.SDK.Models.Manifest.Action;

namespace Lapis.Server.ImportExport.Exporters;

public class ActionExporter(
    ManifestMapper manifestMapper,
    ActionService actionService) : BaseExporter<Action, Data.Models.Action>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Action record) =>
        await Task.Run(() => new ExportItemInfo { Id = record.Id, Name = record.Name, Type = ImportExportRecordType.Action });
    
    public override bool CanExport(Action record) =>
        ExportContext.DataRecord is Data.Models.Game
        || ExportContext.DataRecord is Data.Models.Server
        || ExportContext.DataRecord is Data.Models.Tool;
    
    public override async Task<Action> ExportAsync(Guid id)
    {
        return await actionService.GetAsync(id, manifestMapper.ProjectToManifestAction);
    }
}