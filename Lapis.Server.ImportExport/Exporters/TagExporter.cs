using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class TagExporter(ManifestMapper manifestMapper, TagService tagService) : BaseExporter<Tag, Data.Models.Tag>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Tag record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.Tag,
            Name = record.Name,
        };
    }

    public override bool CanExport(Tag record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<Tag> ExportAsync(Guid id)
    {
        return await tagService.GetAsync(id, manifestMapper.ProjectToManifestTag);
    }
} 