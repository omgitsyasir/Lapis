using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class KeyExporter(
    ManifestMapper manifestMapper,
    KeyService keyService) : BaseExporter<Key, Data.Models.Key>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Key record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.Key,
            Name = new String('*', record.Value.Length),
        };
    }

    public override bool CanExport(Key record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<Key> ExportAsync(Guid id)
    {
        return await keyService.GetAsync(id, manifestMapper.ProjectToManifestKey);
    }
} 