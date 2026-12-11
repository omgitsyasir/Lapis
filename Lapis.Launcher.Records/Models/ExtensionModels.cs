using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Lapis.Launcher.Records.Models;

/// <summary>An installed extension (one version per id).</summary>
[Table("Lapis_Extensions")]
public class InstalledExtensionEntry
{
    [Key]
    public string Id { get; set; } = "";

    public string Version { get; set; } = "";

    public string Kind { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public bool Enabled { get; set; }

    public bool IsExecutable { get; set; }

    public string Folder { get; set; } = "";

    public string SourceKey { get; set; } = "";

    public string? PublisherKey { get; set; }

    public DateTime InstalledOn { get; set; }
}

/// <summary>The player's approval of one version of an extension that runs code.</summary>
[Table("Lapis_ExtensionApprovals")]
public class ExtensionApprovalEntry
{
    [Key]
    public string ApprovalKey { get; set; } = "";

    public string PublisherKey { get; set; } = "";

    public DateTime ApprovedOn { get; set; }
}

[Table("Lapis_TrustedPublishers")]
public class TrustedPublisherEntry
{
    [Key]
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    public DateTime AddedOn { get; set; }
}
