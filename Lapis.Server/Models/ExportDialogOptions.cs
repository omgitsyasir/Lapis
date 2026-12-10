using Lapis.SDK.Enums;

namespace Lapis.Server.Models;

public class ExportDialogOptions
{
    public ImportExportRecordType RecordType { get; set; }
    public Guid RecordId { get; set; }
}