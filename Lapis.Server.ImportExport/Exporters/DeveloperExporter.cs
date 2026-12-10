using Lapis.SDK.Enums;
using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;

namespace Lapis.Server.ImportExport.Exporters;

public class DeveloperExporter(
    ManifestMapper manifestMapper,
    CompanyService companyService) : BaseExporter<Company, Data.Models.Company>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Company record)
    {
        return new ExportItemInfo
        {
            Id = record.Id,
            Type = ImportExportRecordType.Developer,
            Name = record.Name,
        };
    }

    public override bool CanExport(Company record) => ExportContext.DataRecord is Data.Models.Game;

    public override async Task<Company> ExportAsync(Guid id)
    {
        return await companyService.GetAsync(id, manifestMapper.ProjectToManifestCompany);
    }
} 