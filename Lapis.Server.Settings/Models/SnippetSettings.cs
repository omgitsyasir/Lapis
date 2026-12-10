using Lapis.SDK;

namespace Lapis.Server.Settings.Models;

public class SnippetSettings
{
    public string StoragePath { get; set; } = AppPaths.GetConfigPath("Snippets");
}