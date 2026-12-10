using System;
using Lapis.SDK.Helpers;

namespace Lapis.SDK.Tests;

/// <summary>
/// What ProcessTree reads from /proc on Linux to tell when a game has really exited: zombies count as exited, and
/// Wine's own processes (which outlive a game while anything else uses its prefix, such as the pipe relay) don't
/// keep it running. The parsing is checked here on any OS; reading /proc only happens on Linux.
/// </summary>
public class LinuxProcessInfoTests
{
    [Theory]
    [InlineData("1234 (game.exe) S 1200 1234 1234 0 -1", "game.exe", 'S', 1200)]
    [InlineData("77 (Z) Z 1 77 77 0 -1", "Z", 'Z', 1)]
    [InlineData("88 (my game (final)) R 87 88", "my game (final)", 'R', 87)]
    [InlineData("99 (a ) b) X 2 3", "a ) b", 'X', 2)]
    public void Parses_stat_lines(string stat, string comm, char state, int parentId)
    {
        Assert.True(LinuxProcessInfo.TryParseStat(stat, out var parsedComm, out var parsedState, out var parsedParent));

        Assert.Equal(comm, parsedComm);
        Assert.Equal(state, parsedState);
        Assert.Equal(parentId, parsedParent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234 game S 1")]
    [InlineData("1234 (game)")]
    [InlineData("1234 (game) S")]
    [InlineData("1234 (game) SS 1")]
    [InlineData("1234 (game) S x")]
    public void Refuses_what_isnt_a_stat_line(string stat)
        => Assert.False(LinuxProcessInfo.TryParseStat(stat, out _, out _, out _));

    [Theory]
    [InlineData('Z', true)]
    [InlineData('X', true)]
    [InlineData('x', true)]
    [InlineData('S', false)]
    [InlineData('R', false)]
    [InlineData('D', false)]
    [InlineData('T', false)]
    public void Zombies_and_dead_processes_have_exited(char state, bool defunct)
        => Assert.Equal(defunct, LinuxProcessInfo.IsDefunctState(state));

    [Theory]
    [InlineData("services.exe", "C:\\windows\\system32\\services.exe\0", true)]
    [InlineData("winedevice.exe", "C:\\windows\\system32\\winedevice.exe\0", true)]
    [InlineData("explorer.exe", "C:\\windows\\system32\\explorer.exe\0/desktop\0", true)]
    [InlineData("plugplay.exe", "c:\\WINDOWS\\SysWOW64\\plugplay.exe\0", true)]
    [InlineData("winemenubuilder", "C:\\windows\\system32\\winemenubuilder.exe\0-a\0-r\0", true)]
    [InlineData("wineserver", "/usr/lib/wine/wineserver64\0-w\0", true)]
    // The game itself, even when it borrows a system name, isn't Wine's
    [InlineData("explorer.exe", "Z:\\games\\Explorer\\explorer.exe\0", false)]
    [InlineData("services.exe", "/opt/native/services.exe\0", false)]
    [InlineData("Game.exe", "C:\\windows\\system32\\Game.exe\0", false)]
    [InlineData("steam.exe", "C:\\windows\\system32\\steam.exe\0Game.exe\0", false)]
    [InlineData("wine64-preload", "/usr/bin/wine64-preloader\0", false)]
    [InlineData("", "", false)]
    public void Wine_system_processes_are_recognised(string comm, string commandLine, bool wine)
        => Assert.Equal(wine, LinuxProcessInfo.IsWineSystemProcess(comm, commandLine));

    [Fact]
    public void Off_Linux_nothing_reads_proc()
    {
        if (OperatingSystem.IsLinux())
            return;

        Assert.False(LinuxProcessInfo.IsDefunct(Environment.ProcessId));
        Assert.False(LinuxProcessInfo.IsWineSystemProcess(Environment.ProcessId));
    }

    [Fact]
    public void On_Linux_this_process_is_alive_and_not_wine()
    {
        if (!OperatingSystem.IsLinux())
            return;

        Assert.True(LinuxProcessInfo.TryReadStat(Environment.ProcessId, out _, out var state, out _));
        Assert.False(LinuxProcessInfo.IsDefunctState(state));
        Assert.False(LinuxProcessInfo.IsWineSystemProcess(Environment.ProcessId));
    }
}
