using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class ServerHttpPathExporter(ManifestMapper manifestMapper, ServerHttpPathService serverHttpPathService) : BaseExporter<ServerHttpPath, Data.Models.ServerHttpPath>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.ServerHttpPath record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.ServerHttpPath,
            Name = record.Path,
        };
    }

    public override bool CanExport(ServerHttpPath record) => ExportContext.DataRecord is Data.Models.Server;

    public override async Task<ServerHttpPath> ExportAsync(Guid id)
    {
        return await serverHttpPathService.GetAsync(id, manifestMapper.ProjectToManifestServerHttpPath);
    }
} 