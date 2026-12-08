using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.Launcher.Custom.Compatibility;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>Runner discovery, native-or-Wine decisions, the runner environment, prefix save paths and the Wine pipe relay.</summary>
public class CompatibilityTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly Guid GameId = Guid.Parse("6f1c3a52-0d7e-4b8a-9a3c-1e2f3a4b5c6d");

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lapis-compat-{Guid.NewGuid():N}");

    public CompatibilityTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---- Discovery -------------------------------------------------------------------------------------

    [Fact]
    public void ScannerFindsEveryKindInAutoOrder()
    {
        var home = Path.Combine(_root, "home");
        var bin = Path.Combine(_root, "bin");
        var library = Path.Combine(_root, "library");

        Touch(home, ".local", "bin", "umu-run");

        var tools = Path.Combine(home, ".steam", "root", "compatibilitytools.d");
        Touch(tools, "GE-Proton9-20", "proton");
        File.WriteAllText(Path.Combine(tools, "GE-Proton9-20", "compatibilitytool.vdf"),
            "\"compatibilitytools\"\n{\n  \"compat_tools\"\n  {\n    \"GE-Proton9-20\"\n    {\n      \"install_path\" \".\"\n      \"display_name\" \"GE-Proton9-20\"\n    }\n  }\n}\n");
        Touch(tools, "GE-Proton10-2", "proton");
        File.WriteAllText(Path.Combine(tools, "GE-Proton10-2", "version"), "1733000000 GE-Proton10-2\n");
        Touch(tools, "not-a-tool", "readme.txt");

        var steam = Path.Combine(home, ".local", "share", "Steam");
        Touch(steam, "steamapps", "common", "Proton 9.0", "proton");
        Touch(steam, "steamapps", "common", "Proton - Experimental", "proton");
        Touch(steam, "steamapps", "common", "Half-Life", "hl_linux");
        Touch(library, "steamapps", "common", "Proton 8.0", "proton");
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n  \"0\"\n  {{\n    \"path\" \"{steam.Replace("\\", "\\\\")}\"\n  }}\n  \"1\"\n  {{\n    \"path\" \"{library.Replace("\\", "\\\\")}\"\n  }}\n}}\n");

        Touch(bin, "wine64");
        Touch(bin, "wine");

        var scanner = new CompatibilityRuntimeScanner(home, bin, systemBinDirectories: []);
        var runners = scanner.Scan();

        Assert.Equal(
            ["umu", "proton:GE-Proton10-2", "proton:GE-Proton9-20", "proton:Proton 9.0", "proton:Proton 8.0", "proton:Proton - Experimental",
             CompatibilityRunner.WineId(Path.Combine(bin, "wine64")), CompatibilityRunner.WineId(Path.Combine(bin, "wine"))],
            runners.Select(r => r.Id));

        Assert.Equal(Path.Combine(home, ".local", "bin", "umu-run"), runners[0].ExecutablePath);
        Assert.Equal("Custom", runners[1].Source);
        Assert.Equal("Steam", runners[3].Source);
        Assert.Equal(Path.Combine(tools, "GE-Proton9-20", "proton"), runners[2].ExecutablePath);
        Assert.Equal("umu", CompatibilityRuntimeScanner.Auto(runners)!.Id);
        Assert.Equal(steam, scanner.GetSteamClientInstallPath());
    }

    [Fact]
    public void ScannerWithNothingInstalledFindsNothing()
    {
        var scanner = new CompatibilityRuntimeScanner(Path.Combine(_root, "empty"), "", systemBinDirectories: []);

        Assert.Empty(scanner.Scan());
        Assert.Null(CompatibilityRuntimeScanner.Auto([]));
        Assert.EndsWith(Path.Combine(".local", "share", "Steam"), scanner.GetSteamClientInstallPath());
    }

    [Fact]
    public void ParsesVdfAndProtonVersionFiles()
    {
        Assert.Equal("GE-Proton9-20", CompatibilityRuntimeScanner.ParseVdfValue("\"x\" { \"Display_Name\"  \"GE-Proton9-20\" }", "display_name"));
        Assert.Null(CompatibilityRuntimeScanner.ParseVdfValue("\"x\" { \"name\" \"y\" }", "display_name"));
        Assert.Equal(["/mnt/games", @"D:\Steam"], CompatibilityRuntimeScanner.ParseLibraryFolders("\"0\" { \"path\" \"/mnt/games\" \"label\" \"\" } \"1\" { \"path\" \"D:\\\\Steam\" }"));
        Assert.Equal("proton-9.0-4", CompatibilityRuntimeScanner.ParseVersionFile("1724000000 proton-9.0-4\n"));
        Assert.Equal("GE-Proton9-20", CompatibilityRuntimeScanner.ParseVersionFile("GE-Proton9-20"));
        Assert.Null(CompatibilityRuntimeScanner.ParseVersionFile("\n"));
    }

    [Fact]
    public void NaturalOrderComparesNumbersAsNumbers()
    {
        var names = new[] { "GE-Proton9-20", "GE-Proton10-2", "GE-Proton9-3", "GE-Proton10-10" };

        Assert.Equal(["GE-Proton10-10", "GE-Proton10-2", "GE-Proton9-20", "GE-Proton9-3"],
            names.OrderByDescending(n => n, CompatibilityRuntimeScanner.NaturalComparer.Instance));
    }

    // ---- Native or Wine --------------------------------------------------------------------------------

    [Theory]
    [InlineData(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }, "game.x86_64", ExecutableKind.Elf)]
    [InlineData(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }, "game.exe", ExecutableKind.Elf)]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0x90, 0 }, "game", ExecutableKind.Windows)]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0x90, 0 }, "Game.EXE", ExecutableKind.Windows)]
    [InlineData(new byte[] { (byte)'#', (byte)'!', (byte)'/', (byte)'b' }, "start", ExecutableKind.Script)]
    [InlineData(new byte[] { (byte)'e', (byte)'c', (byte)'h', (byte)'o' }, "start.sh", ExecutableKind.Script)]
    [InlineData(new byte[] { 1, 2, 3, 4 }, "data.bin", ExecutableKind.Unknown)]
    public void DetectsByMagicThenExtension(byte[] header, string name, ExecutableKind expected)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, header);

        Assert.Equal(expected, ExecutableKindDetector.Detect(path));
    }

    [Fact]
    public void MissingFilesFallBackToTheirExtension()
    {
        Assert.Equal(ExecutableKind.Windows, ExecutableKindDetector.Detect(Path.Combine(_root, "missing.exe")));
        Assert.Equal(ExecutableKind.Script, ExecutableKindDetector.Detect(Path.Combine(_root, "missing.sh")));
        Assert.Equal(ExecutableKind.Unknown, ExecutableKindDetector.Detect(null));
    }

    [Theory]
    [InlineData(ExecutableKind.Elf, "auto", false)]
    [InlineData(ExecutableKind.Script, "auto", false)]
    [InlineData(ExecutableKind.Unknown, "auto", false)]
    [InlineData(ExecutableKind.Windows, "auto", true)]
    [InlineData(ExecutableKind.Windows, "", true)]
    [InlineData(ExecutableKind.Windows, "native", false)]
    [InlineData(ExecutableKind.Elf, "proton:GE-Proton9-20", false)]
    [InlineData(ExecutableKind.Windows, "proton:GE-Proton9-20", true)]
    public void AutoRunsLinuxBuildsNativelyAndWrapsWindowsPrograms(ExecutableKind kind, string choice, bool wraps)
        => Assert.Equal(wraps, CompatibilityLaunchPlanner.Plan(Request(kind, choice)).Wrap);

    [Fact]
    public void NothingIsWrappedOffLinuxOrWithoutARunner()
    {
        Assert.False(CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows) with { IsLinux = false }).Wrap);
        Assert.False(CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows) with { Runners = [] }).Wrap);
    }

    [Fact]
    public void AMissingChosenRunnerFallsBackToAuto()
    {
        var plan = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "proton:GE-Proton1-1"));

        Assert.True(plan.Wrap);
        Assert.Equal("umu", plan.Runner!.Id);
        Assert.Contains("not found", plan.Reason);
    }

    // ---- Command and environment ---------------------------------------------------------------------------

    [Fact]
    public void UmuGetsWinePrefixCompatDataGameIdAndSteamApiOverrides()
    {
        var plan = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows) with { AppId = "480", ExistingDllOverrides = "d3d9=n,b" });
        var compatData = Path.Combine("/prefixes", GameId.ToString());

        Assert.Equal("/usr/bin/umu-run", plan.FileName);
        Assert.Equal("\"/games/My Game/Game.exe\" -windowed -name \"Player One\"", plan.Arguments);
        Assert.Equal(compatData, plan.CompatDataPath);
        Assert.Equal(Path.Combine(compatData, "pfx"), plan.WinePrefix);

        var env = plan.Environment!;
        Assert.Equal(compatData, env["STEAM_COMPAT_DATA_PATH"]);
        Assert.Equal(Path.Combine(compatData, "pfx"), env["WINEPREFIX"]);
        Assert.Equal("/home/deck/.local/share/Steam", env["STEAM_COMPAT_CLIENT_INSTALL_PATH"]);
        Assert.Equal("umu-480", env["GAMEID"]);
        Assert.Equal("480", env["SteamAppId"]);
        Assert.Equal("d3d9=n,b;steam_api64=n,b;steam_api=n,b", env["WINEDLLOVERRIDES"]);
        Assert.False(env.ContainsKey("PROTON_USE_WINED3D"));
    }

    [Fact]
    public void ProtonRunsItsScriptWithTheVerbAndNoWinePrefix()
    {
        var plan = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "proton:GE-Proton9-20") with
        {
            Defaults = CompatibilityDefaults.Default with { Dxvk = false, Esync = false, Fsync = false },
        });

        Assert.Equal("/steam/compatibilitytools.d/GE-Proton9-20/proton", plan.FileName);
        Assert.StartsWith("waitforexitandrun \"/games/My Game/Game.exe\" ", plan.Arguments);

        var env = plan.Environment!;
        Assert.Equal(Path.Combine("/prefixes", GameId.ToString()), env["STEAM_COMPAT_DATA_PATH"]);
        Assert.False(env.ContainsKey("WINEPREFIX"));
        Assert.Equal("0", env["GAMEID"]);
        Assert.False(env.ContainsKey("SteamAppId"));
        Assert.Equal("1", env["PROTON_USE_WINED3D"]);
        Assert.Equal("1", env["PROTON_NO_ESYNC"]);
        Assert.Equal("1", env["PROTON_NO_FSYNC"]);
        Assert.Equal("steam_api64=n,b;steam_api=n,b", env["WINEDLLOVERRIDES"]);
    }

    [Fact]
    public void WineGetsThePfxPrefixAndSyncSwitchesButNoSteamVariables()
    {
        var plan = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "wine:/usr/bin/wine64"));
        var env = plan.Environment!;

        Assert.Equal("/usr/bin/wine64", plan.FileName);
        Assert.Equal(Path.Combine("/prefixes", GameId.ToString(), "pfx"), env["WINEPREFIX"]);
        Assert.Equal("1", env["WINEESYNC"]);
        Assert.Equal("1", env["WINEFSYNC"]);
        Assert.False(env.ContainsKey("STEAM_COMPAT_DATA_PATH"));
        Assert.False(env.ContainsKey("GAMEID"));
        Assert.Equal(Environment.UserName, plan.Runner!.PrefixUserName);
    }

    [Theory]
    [InlineData(null, "steam_api64=n,b;steam_api=n,b")]
    [InlineData("", "steam_api64=n,b;steam_api=n,b")]
    [InlineData("dxgi=n", "dxgi=n;steam_api64=n,b;steam_api=n,b")]
    [InlineData("steam_api64=b", "steam_api64=n,b;steam_api=n,b")]
    [InlineData("steam_api,winmm=n,b; d3d11 = n", "winmm=n,b;d3d11=n;steam_api64=n,b;steam_api=n,b")]
    [InlineData("STEAM_API64=d;;mscoree", "mscoree;steam_api64=n,b;steam_api=n,b")]
    public void MergesDllOverridesWithTheSteamApiAlwaysWinning(string? existing, string expected)
        => Assert.Equal(expected, CompatibilityLaunchPlanner.MergeDllOverrides(existing, CompatibilityLaunchPlanner.SteamApiOverrides));

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("with space", "\"with space\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\dir\", @"C:\dir\")]
    [InlineData(@"C:\my dir\", "\"C:\\my dir\\\\\"")]
    public void QuotesArgumentsTheWayProcessStartInfoSplitsThem(string value, string expected)
        => Assert.Equal(expected, CompatibilityLaunchPlanner.Quote(value));

    [Fact]
    public void FindsTheAppIdFromManifestThenProfileThenSteamAppIdTxt()
    {
        var manifest = new LANCommander.SDK.Models.Manifest.Game();
        manifest.ExternalIds.Add(new LANCommander.SDK.Models.Manifest.GameExternalId { Provider = "steam", ExternalId = "220" });

        Assert.Equal("220", LapisCompatibility.FindAppId(manifest, null, new Dictionary<string, string?> { ["SteamAppId"] = "70" }));
        Assert.Equal("70", LapisCompatibility.FindAppId(null, null, new Dictionary<string, string?> { ["SteamAppId"] = "70" }));

        var game = Path.Combine(_root, "game");
        Touch(game, "steam_settings", "steam_appid.txt");
        File.WriteAllText(Path.Combine(game, "steam_settings", "steam_appid.txt"), "4000\n");

        Assert.Equal("4000", LapisCompatibility.FindAppId(null, Path.Combine(game, "hl2.exe"), null));
        Assert.Null(LapisCompatibility.FindAppId(null, Path.Combine(_root, "elsewhere", "x.exe"), new Dictionary<string, string?> { ["SteamAppId"] = "abc" }));
    }

    // ---- Save paths ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"%APPDATA%\Studio\Game\Saves", "drive_c/users/steamuser/AppData/Roaming/Studio/Game/Saves")]
    [InlineData("%LocalAppData%/Game/save.dat", "drive_c/users/steamuser/AppData/Local/Game/save.dat")]
    [InlineData(@"%USERPROFILE%\Documents\My Games\Game", "drive_c/users/steamuser/Documents/My Games/Game")]
    [InlineData(@"%ProgramData%\Game", "drive_c/ProgramData/Game")]
    [InlineData(@"%PUBLIC%\Documents\Game", "drive_c/users/Public/Documents/Game")]
    [InlineData(@"%UNKNOWN%\Game", "%UNKNOWN%/Game")]
    public void TranslatesWindowsProfileVariablesIntoThePrefix(string windowsPath, string expected)
    {
        var prefix = Path.Combine("/prefixes", GameId.ToString(), "pfx");
        var translated = PrefixSavePaths.Translate(windowsPath, prefix, "steamuser");

        Assert.Equal(expected.StartsWith('%') ? expected.Replace('/', Path.DirectorySeparatorChar) : Path.Combine(prefix, expected.Replace('/', Path.DirectorySeparatorChar)), translated);
    }

    [Fact]
    public void EveryProfileVariableHasEverySpellingTheSdkFoldsBack()
    {
        var map = PrefixSavePaths.Map("/p/pfx", "steamuser");

        // DeflateEnvironmentVariables folds these exact names back into %NAME% on upload
        foreach (var name in new[] { "LOCALAPPDATA", "APPDATA", "USERPROFILE", "PUBLIC", "ProgramData" })
            Assert.Contains(PrefixSavePaths.Spellings.Values, spellings => spellings.Contains(name));

        Assert.Equal(map.Keys.OrderBy(k => k), PrefixSavePaths.Spellings.Keys.OrderBy(k => k));
    }

    [Theory]
    [InlineData("https://server/api/Saves/Game/6f1c3a52-0d7e-4b8a-9a3c-1e2f3a4b5c6d/Latest", true)]
    [InlineData("https://server/api/Saves/Game/6f1c3a52-0d7e-4b8a-9a3c-1e2f3a4b5c6d/Upload?platform=Linux", true)]
    [InlineData("https://server/api/saves/game/6f1c3a520d7e4b8a9a3c1e2f3a4b5c6d", true)]
    [InlineData("https://server/api/Saves/6f1c3a52-0d7e-4b8a-9a3c-1e2f3a4b5c6d/Download", false)]
    [InlineData("https://server/api/Games/6f1c3a52-0d7e-4b8a-9a3c-1e2f3a4b5c6d", false)]
    public void SaveRequestsNameTheirGame(string url, bool found)
        => Assert.Equal(found ? GameId : null, PrefixSaveEnvironmentHandler.TryGetGameId(new Uri(url)));

    // ---- Wine pipe relay ----------------------------------------------------------------------------------

    [Fact]
    public void RelayProfileTurnsNamedPipesIntoUnixSocketsOfTheSameName()
    {
        var profile = new BridgeProfileDocument
        {
            Transport = BridgeTransportMode.NamedPipe,
            EndpointName = @"\\.\pipe\lapis-bridge-{gameId}",
            EnvironmentVariables = { ["LAPIS_BRIDGE_ENDPOINT"] = "{endpoint}" },
            Bridges =
            {
                new BridgeProfileEntry { Bridge = "transport.named-pipe", Settings = new JsonObject { ["endpoint"] = @"\\.\pipe\extra" } },
                new BridgeProfileEntry { Bridge = "transport.file-watch", Settings = new JsonObject { ["endpoint"] = "{installDir}/achievements.json" } },
            },
        };

        Assert.True(WineBridgeProfile.UsesNamedPipe(profile));

        var relayed = WineBridgeProfile.ForRelay(profile);

        Assert.Equal(BridgeTransportMode.UnixSocket, relayed.Transport);
        Assert.Equal("lapis-bridge-{gameId}", relayed.EndpointName);
        Assert.Equal("transport.unix-socket", relayed.Bridges[0].Bridge);
        Assert.Equal("extra", relayed.Bridges[0].Settings!["endpoint"]!.GetValue<string>());
        Assert.Equal("transport.file-watch", relayed.Bridges[1].Bridge);
        Assert.Equal("{endpoint}", relayed.EnvironmentVariables["LAPIS_BRIDGE_ENDPOINT"]);
        Assert.False(WineBridgeProfile.UsesNamedPipe(relayed));

        // The original is untouched
        Assert.Equal(BridgeTransportMode.NamedPipe, profile.Transport);
        Assert.Equal(@"\\.\pipe\extra", profile.Bridges[0].Settings!["endpoint"]!.GetValue<string>());
        Assert.Equal(@"\\.\pipe\lapis-bridge-x", WineBridgeProfile.PipePath("lapis-bridge-x"));
    }

    [Theory]
    [InlineData("O 1", 'O', 1, "")]
    [InlineData("C 12", 'C', 12, "")]
    [InlineData("D 3 {\"type\":\"ping\"}", 'D', 3, "{\"type\":\"ping\"}")]
    [InlineData("D 3 a b  c\r", 'D', 3, "a b  c")]
    [InlineData("D 3 ", 'D', 3, "")]
    public void ParsesRelayFrames(string line, char kind, int id, string payload)
    {
        Assert.True(RelayFrames.TryParse(line, out var parsedKind, out var parsedId, out var parsedPayload));
        Assert.Equal((kind, id, payload), (parsedKind, parsedId, parsedPayload));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("X 1")]
    [InlineData("D 1")]
    [InlineData("O x")]
    [InlineData("O 0")]
    [InlineData("O -1")]
    [InlineData("O1")]
    public void RejectsBrokenRelayFrames(string? line) => Assert.False(RelayFrames.TryParse(line, out _, out _, out _));

    [Fact]
    public void FormatsRelayFramesOnOneLine()
    {
        Assert.Equal("O 4", RelayFrames.FormatOpen(4));
        Assert.Equal("C 4", RelayFrames.FormatClose(4));
        Assert.Equal("D 4 {\"a\":1}", RelayFrames.FormatData(4, "{\"a\":1}\r\n"));
    }

    [Fact]
    public void ARelayedLaunchUsesProtonsRunVerbSoItDoesNotWaitForTheRelaysWineserver()
    {
        var proton = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "proton:GE-Proton9-20") with { RelaysPipes = true });

        Assert.StartsWith("run \"/games/My Game/Game.exe\"", proton.Arguments);
        Assert.False(proton.Environment!.ContainsKey("PROTON_VERB"));

        // umu-run reads the verb from the environment
        var umu = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows) with { RelaysPipes = true });

        Assert.Equal("run", umu.Environment!["PROTON_VERB"]);
        Assert.DoesNotContain("waitforexitandrun", umu.Arguments);

        // Plain Wine has no verbs
        var wine = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "wine:/usr/bin/wine64") with { RelaysPipes = true });

        Assert.False(wine.Environment!.ContainsKey("PROTON_VERB"));
        Assert.StartsWith("\"/games/My Game/Game.exe\"", wine.Arguments);
    }

    [Fact]
    public void ALaunchWithoutARelayKeepsWaitForExitAndRun()
    {
        var proton = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "proton:GE-Proton9-20"));
        var umu = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows));

        Assert.StartsWith("waitforexitandrun ", proton.Arguments);
        Assert.False(umu.Environment!.ContainsKey("PROTON_VERB"));
    }

    [Fact]
    public void RelayRunsThroughTheGamesRunnerWithRunInPrefix()
    {
        var plan = CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows, "proton:GE-Proton9-20"));
        var (fileName, arguments) = WinePipeRelayProcess.BuildCommand(plan, "/prefixes/x/lapis/lapis-pipe-relay.exe", "lapis-bridge-1");

        Assert.Equal("/steam/compatibilitytools.d/GE-Proton9-20/proton", fileName);
        Assert.Equal("runinprefix /prefixes/x/lapis/lapis-pipe-relay.exe lapis-bridge-1", arguments);

        var umu = WinePipeRelayProcess.BuildCommand(CompatibilityLaunchPlanner.Plan(Request(ExecutableKind.Windows)), "/p/relay.exe", "pipe");

        Assert.Equal(("/usr/bin/umu-run", "/p/relay.exe pipe"), umu);
    }

    [Fact]
    public async Task RelayForwardsFramesBothWaysThroughTheBridgeSocket()
    {
        var received = new List<string>();
        var gotPayload = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gameId = Guid.NewGuid();

        var context = new GameBridgeContext
        {
            GameId = gameId,
            Profile = new BridgeProfileDocument { GameId = gameId },
            Settings = new JsonObject(),
            Endpoint = $"lapis-relay-{Guid.NewGuid():N}",
            ResolvePlaceholders = new BridgePlaceholders(gameId, null, null).Resolve,
            OnConnected = async c => await c.SendAsync(BridgeMessages.CreateStateSync(["ACH_A"])),
            OnPayload = p =>
            {
                lock (received)
                    received.Add(p.Text);

                gotPayload.TrySetResult(p.Text);
                return ValueTask.CompletedTask;
            },
        };

        await using var session = await new UnixSocketBridge(NullLogger<UnixSocketBridge>.Instance).StartAsync(context, CancellationToken.None);

        // The relay's stdout (frames for the launcher) and stdin (frames for the relay)
        using var relayStdout = new AnonymousPipeServerStream(PipeDirection.Out);
        using var hostReads = new AnonymousPipeClientStream(PipeDirection.In, relayStdout.ClientSafePipeHandle);
        using var relayStdin = new AnonymousPipeServerStream(PipeDirection.In);
        using var hostWrites = new AnonymousPipeClientStream(PipeDirection.Out, relayStdin.ClientSafePipeHandle);

        var toHost = new StreamWriter(relayStdout, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var fromHost = new StreamReader(relayStdin, Encoding.UTF8);

        var host = new WinePipeRelayHost(new StreamReader(hostReads, Encoding.UTF8), hostWrites, WinePipeRelayHost.UnixSocket(session.Endpoint));
        var running = Task.Run(() => host.RunAsync(CancellationToken.None));

        // A game connects to the pipe inside Wine: the bridge greets it through the relay
        await toHost.WriteLineAsync(RelayFrames.FormatOpen(1));

        var greeting = await fromHost.ReadLineAsync().WaitAsync(Wait);
        Assert.True(RelayFrames.TryParse(greeting, out var kind, out var id, out var payload));
        Assert.Equal(('D', 1), (kind, id));
        Assert.Contains("state.sync", payload);
        Assert.Contains("ACH_A", payload);

        // The game's line reaches the bridge as it was sent
        await toHost.WriteLineAsync(RelayFrames.FormatData(1, "{\"apiName\":\"ACH_B\"}"));
        Assert.Equal("{\"apiName\":\"ACH_B\"}", await gotPayload.Task.WaitAsync(Wait));

        // The launcher's own messages reach the game
        var duplex = Assert.IsAssignableFrom<IDuplexGameBridgeSession>(session);
        Assert.Equal(1, await duplex.SendAsync(BridgeMessages.CreateAchievementUnlock("ACH_C")));

        var unlock = await fromHost.ReadLineAsync().WaitAsync(Wait);
        Assert.StartsWith("D 1 ", unlock);
        Assert.Contains("ACH_C", unlock);

        // The game hangs up: its socket connection closes too
        await toHost.WriteLineAsync(RelayFrames.FormatClose(1));
        await WaitUntil(() => host.ConnectionCount == 0 && duplex.ConnectedClients == 0);

        // The relay exits: the host stops
        toHost.Dispose();
        await running.WaitAsync(Wait);
    }

    [Fact]
    public async Task RelayClosesAPipeClientTheBridgeCantTake()
    {
        using var relayStdout = new AnonymousPipeServerStream(PipeDirection.Out);
        using var hostReads = new AnonymousPipeClientStream(PipeDirection.In, relayStdout.ClientSafePipeHandle);
        using var relayStdin = new AnonymousPipeServerStream(PipeDirection.In);
        using var hostWrites = new AnonymousPipeClientStream(PipeDirection.Out, relayStdin.ClientSafePipeHandle);

        var toHost = new StreamWriter(relayStdout, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var fromHost = new StreamReader(relayStdin, Encoding.UTF8);

        var host = new WinePipeRelayHost(new StreamReader(hostReads, Encoding.UTF8), hostWrites, _ => throw new IOException("no socket"));
        var running = Task.Run(() => host.RunAsync(CancellationToken.None));

        await toHost.WriteLineAsync(RelayFrames.FormatOpen(7));

        Assert.Equal("C 7", await fromHost.ReadLineAsync().WaitAsync(Wait));
        Assert.Equal(0, host.ConnectionCount);

        toHost.Dispose();
        await running.WaitAsync(Wait);
    }

    // ---- Helpers -------------------------------------------------------------------------------------------

    private static readonly IReadOnlyList<CompatibilityRunner> Runners =
    [
        new(CompatibilityRunner.UmuId, "umu-run", CompatibilityRunnerKind.Umu, "/usr/bin/umu-run", "System"),
        new("proton:GE-Proton9-20", "GE-Proton9-20", CompatibilityRunnerKind.Proton, "/steam/compatibilitytools.d/GE-Proton9-20/proton", "Custom"),
        new("wine:/usr/bin/wine64", "wine64", CompatibilityRunnerKind.Wine, "/usr/bin/wine64", "System"),
    ];

    private static CompatibilityLaunchRequest Request(ExecutableKind kind, string choice = "auto") => new(
        GameId,
        "/games/My Game/Game.exe",
        "-windowed -name \"Player One\"",
        kind,
        choice,
        Runners,
        CompatibilityDefaults.Default,
        "/prefixes",
        "/home/deck/.local/share/Steam");

    private static void Touch(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not met");

            await Task.Delay(25);
        }
    }
}
