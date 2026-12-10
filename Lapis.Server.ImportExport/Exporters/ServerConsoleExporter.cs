using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class ServerConsoleExporter(ManifestMapper manifestMapper, ServerConsoleService serverConsoleService) : BaseExporter<ServerConsole, Data.Models.ServerConsole>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.ServerConsole record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.ServerConsole,
            Name = record.Name,
        };
    }

    public override bool CanExport(ServerConsole record) => ExportContext.DataRecord is Data.Models.ServerConsole;

    public override async Task<ServerConsole> ExportAsync(Guid id)
    {
        return await serverConsoleService.GetAsync(id, manifestMapper.ProjectToManifestServerConsole);
    }
} 