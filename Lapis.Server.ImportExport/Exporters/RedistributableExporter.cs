using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;

namespace Lapis.Server.ImportExport.Exporters;

public class RedistributableExporter(RedistributableService redistributableService) : BaseExporter<Redistributable, Data.Models.Redistributable>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Redistributable record)
    {
        return new ExportItemInfo()
        {
            Id = record.Id,
            Name = record.Name,
        };
    }

    public override bool CanExport(Redistributable record) => true;

    public override async Task<Redistributable> ExportAsync(Guid id)
    {
        var redistributable = await redistributableService.GetManifestAsync(id);

        // The queue fills these from the records the user actually selected, so anything the
        // manifest already carries has to be cleared first or every child is written out twice.
        redistributable.Archives = new List<Archive>();
        redistributable.Scripts = new List<Script>();

        return redistributable;
    }
} 