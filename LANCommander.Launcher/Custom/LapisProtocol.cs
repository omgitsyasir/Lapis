using System;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// Which links Lapis opens. The OS sends it <c>lapis://</c> links only (see <see cref="LapisBrand.ProtocolScheme"/>),
/// but a <c>lancommander://</c> link passed on its command line or to the running instance is opened
/// too: the paths and query are the same, only the scheme differs.
/// </summary>
public static class LapisProtocol
{
    public static bool IsLegacyUrl(string? value) =>
        value != null && value.StartsWith($"{LapisBrand.LegacyProtocolScheme}:", StringComparison.OrdinalIgnoreCase);
}
