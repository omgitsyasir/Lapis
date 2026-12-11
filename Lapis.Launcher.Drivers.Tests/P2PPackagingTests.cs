using System.Text.RegularExpressions;
using Lapis.Launcher.Drivers.P2P;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

public class P2PPackagingTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Lapis.slnx")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Lapis.slnx not found above the test folder");
    }

    [Fact]
    public void The_fetch_script_pins_the_version_the_daemon_checks_for()
    {
        var script = File.ReadAllText(Path.Combine(Root(), "Scripts", "fetch-lapis-p2p.ps1"));

        Regex.Match(script, @"\[string\] \$Version = '([^']+)'").Groups[1].Value.ShouldBe(P2POptions.PinnedVersion);
        script.ShouldContain("SHA256SUMS");
        script.ShouldContain("Data' 'Libraries'");
    }

    [Fact]
    public void The_installer_and_both_launcher_builds_bundle_it()
    {
        var root = Root();

        File.ReadAllText(Path.Combine(root, ".github", "actions", "build-launcher", "action.yml")).ShouldContain("fetch-lapis-p2p.ps1");
        File.ReadAllText(Path.Combine(root, "packaging", "windows", "build-installer.ps1")).ShouldContain("fetch-lapis-p2p.ps1");
        File.ReadAllText(Path.Combine(root, "Scripts", "build-lapis.ps1")).ShouldContain("fetch-lapis-p2p.ps1");
    }
}
