using Lapis.SDK.Models.Manifest;
using Lapis.Server.ImportExport.Models;
using Lapis.Server.Services;
using Lapis.Server.Services.Mappers;
using Action = Lapis.SDK.Models.Manifest.Action;

namespace Lapis.Server.ImportExport.Exporters;

public class ToolExporter(ManifestMapper manifestMapper, ToolService toolService) : BaseExporter<Tool, Data.Models.Tool>
{
    public override async Task<ExportItemInfo> GetExportInfoAsync(Data.Models.Tool record)
    {
        return new ExportItemInfo()
        {
            Id = record.Id,
            Name = record.Name,
        };
    }

    public override bool CanExport(Tool record) => true;

    public override async Task<Tool> ExportAsync(Guid id)
    {
        var tool = await toolService.GetAsync(id, manifestMapper.ProjectToManifestTool);

        // The queue fills these from the records the user actually selected, so anything the
        // projection loaded has to be cleared first or every child is written out twice.
        tool.Archives = new List<Archive>();
        tool.Scripts = new List<Script>();
        tool.Actions = new List<Action>();

        return tool;
    }
} 