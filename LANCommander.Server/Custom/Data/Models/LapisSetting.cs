namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// A Lapis server setting (table <c>Lapis_Settings</c>), kept in the database so the upstream
/// <c>Settings.yml</c> and its model stay untouched.
/// </summary>
public class LapisSetting
{
    public string Key { get; set; } = "";

    public string? Value { get; set; }

    public DateTime UpdatedOn { get; set; }
}
