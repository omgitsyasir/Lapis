using Lapis.SDK.Models;

namespace Lapis.Launcher.Models;

public class ImportItem
{
    public Guid Id { get; set; }
    public string Name { get; set; }

    public ImportItem(Guid id, string name)
    {
        Id = id;
        Name = name;
    }
}