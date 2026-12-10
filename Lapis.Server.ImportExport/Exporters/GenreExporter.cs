using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class GenreExporter(
    ManifestMapper manifestMapper,
    GenreService genreService) : BaseExporter<Genre, Data.Models.Genre>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Genre record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.Genre,
            Name = record.Name,
        };
    }

    public override bool CanExport(Genre record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<Genre> ExportAsync(Guid id)
    {
        return await genreService.GetAsync(id, manifestMapper.ProjectToManifestGenre);
    }
} 