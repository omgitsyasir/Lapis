# CLAUDE.md

**Lapis** is our own game platform, built on a fork of `LANCommander/LANCommander` (`upstream`); `origin` is `omgitsyasir/Lapis`. We own both halves, the server (`LANCommander.Server*`) and the launcher (`LANCommander.Launcher*`), and change either as the product needs.

Branches: `lancommander` tracks `upstream/main`; `main` is the Lapis release branch; `dev` (off `main`) is where work happens and is committed. Commits are authored by Yasir Mumtaz Soomro and carry no `Co-Authored-By` trailers.

"Lapis" is the user-facing name only. C# namespaces, project and `.csproj` names and assembly names stay `LANCommander.*` so upstream fixes still cherry-pick and merge cleanly.

## Build

```powershell
dotnet build LANCommander.Launcher/LANCommander.Launcher.csproj
```

```powershell
dotnet build LANCommander.Server/LANCommander.Server.csproj
```

.NET 10. The launcher is Avalonia with CommunityToolkit.Mvvm; the server is ASP.NET Core with Blazor UI (`LANCommander.Server.UI`), EF Core (SQLite, MySQL, PostgreSQL providers) and Hangfire. NuGet vulnerability warnings are expected. Launcher tests: `LANCommander.Launcher.Tests`, `LANCommander.Launcher.Services.Tests`. Server tests: `LANCommander.Server.Tests`, `LANCommander.Server.UI.Tests`.

Many `FixtureVisualTests` baselines fail on Windows dev machines before any change (around 100); compare a run before and after your change rather than expecting green, and don't refresh baselines from a Windows machine.

## Isolation rules (keep upstream merges clean)

These apply to both halves. "Upstream file" means any file that exists in `upstream`.

1. **New code goes in a `Custom/` folder** of the project it extends, namespace `<Project>.Custom` (e.g. `LANCommander.Launcher/Custom/`, `LANCommander.Server/Custom/`). SDK-style projects pick up `.cs`, `.axaml` and `.razor` there without edits; assets need an item, added in the project's `Custom/*.props` (see the launcher's `Custom/Lapis.props`).
2. **Prefer, in order:** a plugin extension interface, DI registration or replacement (including `ConfigureHttpClientDefaults`, decorators, `PostConfigure`), `IViewRegistry` / server UI extension points, and only then an edit to an upstream file.
3. **One registration entry point per host**, called by one hooked line:
   - Launcher: `Custom/CustomServices.cs` (`AddCustomClient`), called in `App.ConfigureServices` (`App.axaml.cs`) before `services.AddLauncherPlugins()`, which must stay last.
   - Server: `Custom/CustomServices.cs` (create it when first needed), called once from `LANCommander.Server/Program.cs` beside `builder.AddLANCommanderServices()`.
4. **An unavoidable upstream edit is a small hook into `Custom/`**, marked `// CUSTOM:` (`<!-- CUSTOM: -->` in XAML/csproj, `@* CUSTOM: *@` in Razor). No logic, reformatting, renames or moves in upstream files. Replacing a literal with a `Custom` constant is fine (`private const string PipeName = LapisBrand.InstancePipeName; // CUSTOM: ...`). Hide rather than delete upstream UI (`IsVisible="False"`), so the upstream block still merges.
5. **Avoid changing** `LANCommander.SDK`, the Services, Plugins and Settings projects, `LANCommander.Server.Data*` migrations and `Directory.*.props`. Keep upstream-worthy fixes in separate commits so they can go upstream on their own.
6. **New projects** that both halves share (contracts, DTOs) are named `LANCommander.Custom.*` (e.g. `LANCommander.Custom.Contracts`), referenced from the `Custom/` code of each host. They never depend on the launcher or server apps, only on the SDK.
7. **Server-side data** for Lapis features goes in its own tables and its own EF migrations under `LANCommander.Server/Custom/` (or a `LANCommander.Custom.*` data project), never as columns on upstream entities.
8. **Launcher <-> server contracts** are versioned. A launcher must keep working, degraded, against a server without a Lapis feature (feature-detect, don't assume), and against stock LANCommander servers where practical.

## Versioning

`Lapis.Version.props` (repo root) holds `LapisVersion` (0.1.1) and the Lapis repository URL; bump `LapisVersion` there for each release. It is imported by `LANCommander.Custom.Contracts` and each host's `Custom/Lapis.props`, and stamps `AssemblyMetadata` (`LapisVersion`, `LANCommanderVersion`) read by `LapisVersionInfo` (`LANCommander.Custom.Contracts/LapisVersionInfo.cs`: `Display` = `Lapis v0.1.1 (based on LANCommander v2.2.1)`, repository owner/name/URL).

Assemblies keep the LANCommander base `Version` from `Directory.Build.props`: `X-API-Version` compatibility checks, the updater's asset-name matching and plugin host versions all depend on it, so never set it to the Lapis version. Lapis's version is shown in the launcher's Settings → Updates card, the server's footer and sidebar, and the `X-Lapis-Version` header on every server response (`Custom/Updates/LapisVersionHeaderStartupFilter.cs`).

Updates: `Custom/Updates/LapisGitHubService.cs` replaces `IGitHubService` so update checks, release notes and online launcher artifacts come from `omgitsyasir/Lapis`. Releases are tagged `lapis-v{LapisVersion}` (`LapisGitHubService.TagPrefix`; the first release, `v0.1.0`, predates the prefix and is still read) and keep upstream's asset names (which carry the base version). The running base version's tag maps to this build's Lapis release, and a newer Lapis release reads as just above the running base. GitHub errors mean "no update". The launcher's self-updater still compares base versions in file names, so a Lapis release on an unchanged base doesn't prompt launchers to update.

Releases: run `pwsh -ExecutionPolicy Bypass -File Scripts/release.ps1` (`-DryRun` to check first; the bypass is for this process only, as Windows blocks unsigned scripts by default) on a clean, pushed-or-ahead `dev` after bumping `LapisVersion`. It fast-forwards `main` to `dev`, pushes both, then pushes `lapis-v{LapisVersion}` in its own `git push` (GitHub skips tag triggers for pushes carrying too many refs). Never tag Lapis releases `v*`: upstream LANCommander used `v0.0.1`-`v0.9.1` and `v1.x`/`v2.x`, and its tags (fetched into local clones before `remote.upstream.tagopt --no-tags`) name upstream commits; a pushed upstream `v0.1.1` was what broke the first `v0.1.1` release. Don't push all tags (`git push --tags`).

`.github/workflows/lapis-release.yml` runs for `lapis-v*` tags on `main`, or by hand **on the tag** (Actions -> Lapis Release -> Use workflow from: `lapis-vX.Y.Z`), since upstream's reusable builds check out the run's own ref; it refuses a branch ref. `Scripts/lapis-versions.sh` (its Versions step; run it locally with `TAG=lapis-vX.Y.Z bash Scripts/lapis-versions.sh`) requires `Lapis.Version.props` with a `LapisVersion` matching the tag, and takes the base version from `Directory.Build.props`, else a csproj `<Version>`, else the newest upstream `v1+` tag. It calls upstream's `LANCommander.Server.yml`/`LANCommander.Launcher.yml` with the base version, pushes `ghcr.io/omgitsyasir/lapis-server:v{LapisVersion}` (+`latest` for non-prereleases, linux/amd64), and attaches `Lapis-win-x64-v{LapisVersion}.zip`, `Lapis-linux-x64-v{LapisVersion}.tar.gz` (named from the tag, `lapis-` stripped) and the upstream-named launcher zips (`LANCommander.Launcher-{Platform}-x64-v{base}.zip`). Keep those: upstream's `UpdateService` only lists assets containing `LANCommander.Launcher` and parses that pattern, so without them launchers stop self-updating. Locally: `pwsh Scripts/build-lapis.ps1` (`-SkipDocker`, `-SkipLauncher`) writes the same to `artifacts/lapis/`.

Upstream workflows with automatic triggers (push, pull_request, schedule, release, workflow_run) have a `# CUSTOM:` `if: github.repository == 'LANCommander/LANCommander' || github.event_name == 'workflow_dispatch'` on their root jobs, so on Lapis they show as skipped instead of failing; they still run when started by hand. Add the same line to the root jobs of any new upstream workflow that arrives with a merge.

## Lapis identity and side-by-side install

Lapis must run beside a stock LANCommander launcher on the same machine without sharing state. All of it is in the launcher's `Custom/`:

- `LapisBrand.cs`: product name, window title, tray tooltip, AppUserModelId, Linux desktop id, single-instance mutex and pipe names, data folder name, icon URI.
- `LapisPaths.cs`: pins `AppPaths` to `%LocalAppData%\Lapis` (Windows), `$XDG_DATA_HOME/Lapis` i.e. `~/.local/share/Lapis` (Linux, SteamOS), `~/Library/Application Support/Lapis` (macOS). Called at the top of `Program.Main` (after the packaging-worker and update-handover early exits). Settings, `LANCommander.db`, media, caches, logs, script drafts and plugins all resolve under it. `LANCOMMANDER_DATA_DIR` and the headless `--DataDirectory` argument still override it. Bundled binaries (`Data\Libraries\`) stay beside the executable.
- `Lapis.props`: window/exe icon (`Custom/Assets/lapis.ico`, multi-size, generated from `lapis.png`), `AssemblyTitle`/`Product`, and `Custom/Assets/**` as Avalonia resources. Imported at the end of `LANCommander.Launcher.csproj`.
- `LapisProtocol.cs` + `LapisBrand.ProtocolScheme`: Lapis registers `lapis://` links (`lapis://game/{id}`, `/play`, `/join`, same paths and query as stock) with the OS, in `HKCU\Software\Classes\lapis` and `lapis-url-handler.desktop`. Stock keeps `lancommander://`. A `lancommander://` link handed to Lapis directly (command line, second instance) still opens. The server never builds these links, so it needs no change. Tests: `LANCommander.Launcher.Tests/Custom/LapisProtocolTests.cs`.
- `Theme/LapisStyles.axaml`: every `Window`'s icon and the tray menu styles (the Win32 tray menu window is named after the tooltip, `AvaloniaTrayPopupRoot_Lapis`). Included from `Theme/AppStyles.axaml`.

- `Custom/Views/LapisWordmark` (gem SVG + `LAPIS` TextBlock in a Viewbox): replaces upstream's `Assets/logo.svg` (hidden, `IsVisible="False"`) on the server selection, login, splash and update screens.

Not yet separated: `Path.GetTempPath()/LANCommander` scratch folders. The self-updater installs whatever launcher build the connected server offers.

## Bridge Profiles (game-to-launcher integrations)

**Status: server stores and serves profiles; the launcher runs them (transports, env injection, achievement unlocks).** This is the pattern every game-to-launcher integration must follow, so integrations stay data, not special cases.

Today: `BridgeProfileDocument` and `BridgeTransportMode` (`NamedPipe`, `UnixSocket`, `LocalHttp`, `FileWatch`) are in `LANCommander.Custom.Contracts/Bridges/`; the document also carries `transport`, `endpointName`, `fieldMappings` and `environmentVariables` beside the `bridges` list. The server stores profiles in `Lapis_BridgeProfiles` (`LANCommander.Server/Custom/Bridges/BridgeProfileService.cs`), edits the default one under Settings → Integrations → Steam, and serves `GET /api/Custom/BridgeProfile[?gameId=]` (a game's profile merged over the default). `IGameBridge` (`LANCommander.Custom.Contracts/Bridges/IGameBridge.cs`) publishes a settings schema; the launcher checks entry settings against it, the server still checks key format only.

A *Bridge* is how a running game and Lapis talk to each other: reading the game's state (rich presence, match results, achievements), driving it (launch arguments, config files, overlays), or moving its data (save locations beyond the manifest's save paths). A *Bridge Profile* is the per-game configuration that says which bridges a game uses and how.

Not to be confused with the SDK's existing compatibility "bridge" (`CompatibilityResolver.GetBridge`, a runtime shim such as Proton). Name new types `BridgeProfile*` / `IGameBridge`, never just `Bridge`.

Rules:

1. **Profiles are declarative and versioned data.** A profile is a document (`schemaVersion`, `gameId`, a list of `{ bridge: "<key>", settings: { ... } }` entries) authored on the server, stored in Lapis-owned server tables, and delivered to the launcher with the game (feature-detected endpoint). The launcher caches the last profile it received under the Lapis data folder so bridges work offline.
2. **Bridges are implementations behind one interface** (`IGameBridge` in `LANCommander.Custom.Contracts`), each identified by a stable string key (`presence.log-tail`, `saves.extra-paths`, `interposer.options`, ...). They are registered through DI in each host's `CustomServices`; plugins may add more. A profile naming an unknown key is skipped with a warning, never an error.
3. **No game-specific code paths in core code.** Anything that knows about one title lives in a profile (data) or, at most, in a bridge implementation keyed generically enough to serve other games.
4. **Settings are validated against each bridge's schema** on the server when a profile is saved, and again in the launcher before use. Each bridge publishes its settings schema so the server UI can render an editor for it.
5. **Lifecycle hooks come from the existing plugin events** (`GameBeforeLaunchEvent`, `GameAfterExitEvent`, install events in `LANCommander.SDK/Plugins/Events/`) and `IGameProcessStarter`; a bridge never patches `GameClient.RunAsync`. The Interposer is a transport a bridge may configure, not a separate integration path.
6. **Bridges fail soft.** A throwing bridge is logged and disabled for that session; the game still launches.
7. **Results flow back through versioned contracts** (rule 8 above), so a server without the receiving feature simply ignores them.

## Lapis launcher features (`LANCommander.Launcher/Custom/`)

- Startup: `CustomServices.StartCustomClient` (hooked in `App.OnFrameworkInitializationCompleted` right after the provider is built) starts `LapisClientStartup`: on startup, connect and `UserLoggedInEvent` it probes `GET /api/Custom/Capabilities` (`LapisCapabilityService`; a response without `X-Lapis-Api-Version` means a stock server and turns features off), refreshes the default profile and syncs queued unlocks.
- Local store: `LapisStore` is its own SQLite file, `lapis.db` in the data folder (never tables in upstream `LANCommander.db`): `Lapis_KeyValues` (capabilities, user id, cached profiles, local override, achievement lists; keyed per server) and `Lapis_PendingUnlocks`. `LapisApiClient` calls `/api/Custom` through the SDK's `ApiRequestFactory` and never throws.
- Bridges (`Custom/Bridges/`): `BridgeProfileStore` (fetch with 3 s launch timeout, cache, `LocalBridgeOverride` from Settings), `BridgeRuntime` (starts the profile's transport plus listed bridges on `GameBeforeLaunchEvent`, stops on `GameAfterExitEvent` or a watchdog), transports keyed `transport.named-pipe|unix-socket|local-http|file-watch` in `Transports/` (line-delimited JSON for pipe and socket, one payload per POST for HTTP, whole-file reads with `*`/`**` globs for file watch). Pipe and socket are duplex (`IDuplexGameBridgeSession`, `IGameBridgeConnection`, `GameBridgeContext.OnConnected` in the contracts): protocol v2 in `BridgeMessages` sends `{"v":2,"type":"state.sync","unlocked":[...]}` when a game connects and again on its `session.start`, answers `ping` with `pong`, and `BridgeRuntime.NotifyAchievementUnlockAsync` sends `achievement.unlock` (Test Unlock while running). Control messages (`session.start|end`, `ping`, `pong`, `state.sync`, and gbe_fork's `achievement.cleared`, `stats.reset`, `screenshot.saved`, `bridge.dropped`) never reach the mapper's skip notes, and the mapper never reads a message of those types as an unlock, whatever the mappings (`achievement.cleared` carries `data.apiName`). Lost events (`bridge.dropped` `data.count`, or `session.end` `data.dropped`) trigger a `BridgeScanner.ScanAsync` of the game's file watches, at most every 10 s per run; clears and resets are only traced (unlocks are kept). Writes never flush (a pipe flush waits for the reader) and time out after 2 s, after which that client is written to no more; the pipe has 64 KB buffers and `PipeOptions.CurrentUserOnly` (only this user connects, and another user's pipe of the same name fails the start). Outside Windows a named pipe is never served: `WineBridgeProfile.ForPlatform` makes each one the Unix socket of the same name (`$XDG_RUNTIME_DIR/{name}.sock`, `.sock` added only when the name has no dot, as gbe_fork's POSIX build resolves it), for native and Wine games alike (and in the Integrations connection test). The run's watchdog (`CheckRuns`) and the overlay's never throw: `GameClient.IsRunning` reads a plain dictionary the launch thread changes, so `BridgeRuntime.GameRunning` reads a failed lookup as still running. `BridgePayloadMapper` maps JSON or INI through `fieldMappings` (`payload.format`, `payload.records`, `achievement.apiName|unlockedAt|earned`; `@key` is a record's property name; `a|b` in a path takes the first with a value). With no record mappings it reads the emulator formats as they are: NDJSON event streams (each line with a top-level `apiName`), Goldberg / gbe_fork `achievements.json` (`earned`, `earned_time`) and CODEX / RUNE / SmartSteamEmu `achievements.ini` (`[ACH]` sections, `Achieved`/`Unlocked`, `UnlockTime`/`Time`); auto-detect treats a first line like `[ACH_WIN]` as INI, not a JSON array. Placeholders: `{gameId}`, `{userId}`, `{pid}` (launcher's), `{installDir}`, `{tempDir}`, and `{endpoint}` in env vars.
- One-shot scan: `Custom/Bridges/BridgeScanner.cs` reads every FileWatch endpoint of a game's resolved profile (the transport, plus `transport.file-watch` entries with their own `endpoint`), install folder from the launcher's `GameService`, and reports earned unlocks without toasts. `ResyncAsync` (scan, send the queue, reload from the server) backs the Achievements tab's **Refresh** button (beside the progress counter) and **Force Full Resync** (`force`: forgets the cached list and queues unlocks the launcher already has; the server keeps the earliest time). `GetStatusAsync` gives the bridge pill's text. Opening a game's page (`CloudStatusView`, via the pill's view model) calls `BridgeProfileStore.RefreshForGameInBackground` (online, at most every 10 s per game), and the pill follows `BridgeProfileStore.Changed`, so a transport changed on the server shows without a launch.
- Player Identity (`Custom/Identity/`): `LapisPlayerIdentity` (persona name, empty = the signed-in user name; SteamID64, 17 digits, default Goldberg's `76561197960287930`; in `lapis.db`) and its settings card (`PlayerIdentitySettingsExtension`, first on the page, Reset to Default). Every launched game gets `LAPIS_PLAYER_NAME`, `LAPIS_STEAM_ID` and `LAPIS_SUPPRESS_EMULATOR_OVERLAY=1`, profile or not, over a profile's variables of the same name.
- Env injection: `BridgeEnvironmentProcessStarter` decorates the registered `IGameProcessStarter` (Interposer on Windows) and sets the profile's env vars on `StartInfo` (switching off `UseShellExecute` only for .exe/.com/.bat/.cmd on Windows). The Interposer's injector path builds its own start info and drops them.
- Achievement progress: `achievement.progress` messages (`{"type":"achievement.progress","data":{"apiName","current","max"}}`, also `currentProgress`/`maxProgress` or flat) and the emulator files' own fields (Goldberg `progress`/`max_progress`, CODEX `CurProgress`/`MaxProgress`) are read by `BridgePayloadMapper.MapAchievementProgress` (`BridgePayloadMapper.Progress.cs`) and never count as unlocks. `AchievementService.ReportProgressAsync` merges them into `Lapis_AchievementProgress` in `lapis.db` (never backwards, clamped to the max, schema max wins; `Pending` until sent), raises `ProgressChanged` (the tab's bars move without a reload), unlocks through `ReportUnlocksAsync` once progress reaches the max, and `CoalescingTrigger` sends one `POST .../Achievements/Progress` per game per 2 s window (`SyncAsync` retries what's pending; only if the server lists `achievements.progress`). `state.sync` carries `"progress":{"<apiName>":{"current":12,"max":50}}` for locked achievements. Locked, non-secret rows with a max show a bar and `18 / 25`.
- Achievements (`Custom/Achievements/`): `AchievementService` queues unlocks, toasts new ones (`AchievementToastWindow`: borderless, never activated, click-through on Windows only, bottom-right of the foreground window's display; exclusive-fullscreen games hide it), posts to `.../Achievements/Unlock`, caches lists and icons (`Cache/Lapis/Achievements/`; each download goes to its own `{id}.{guid}.img.tmp`, and `LapisApiClient.GetBytesAsync` refuses non-success and HTML responses). UI: `Custom/Views/AchievementsSummaryView` (hooked at the top of `GameDetailView.axaml`'s details rail) and the Achievements tab (`AchievementsTabExtension`, an `IGameDetailTabExtension`).
- Live telemetry (v2): `presence.update` / `presence.clear` / `stat.update` / `cloud.file` from games are control messages (`BridgeMessages.TelemetryTypes`; never reach the mapper's skip notes), read by `BridgePayloadMapper.MapTelemetry` (`BridgePayloadMapper.Telemetry.cs`; fields in `data` or top level) into `LiveSessionStore` (memory only, per running game: presence, stat start/current/delta, last 20 cloud file events; `Begin` on launch, `End` on exit). Outbound: `BridgeRuntime.SendOverlayStateAsync` (`overlay.state`), `SendPrimaryControllerAsync` (`controller.primary`), `SendTriggerScreenshotAsync` (`screenshot.trigger`), each returning how many clients took it.
- Overlay (`Custom/Overlay/`): `LapisOverlayOptions` (in `lapis.db`: toasts on, corner, duration, milestone toasts and step, chime, drawer on, shortcut, Guide, LB+RB+Back chord; Settings → Overlay card, `OverlaySettingsExtension`). Toasts: `AchievementToastService` queues through `ToastQueue` (newer milestone replaces a queued one, an unlock drops its milestones, past capacity oldest milestones go first); `AchievementService.ReportProgressAsync` toasts milestones via `ProgressMilestones.Crossed` (never for hidden achievements, never at 100%); `ToastChime` synthesises the unlock chime (winmm `PlaySound`, `paplay`/`aplay`). `OverlayInputService` polls at ~60 Hz only while a game runs: `XInputBackend` (Windows; `XInputGetStateEx` ordinal 100 for Guide, `GetAsyncKeyState`) or `EvdevBackend` (Linux; non-blocking `/dev/input/event*`, `BTN_MODE`; keyboards need the `input` group); `ChordDetector` and `PadNavigator` (`Input/PadModel.cs`, XInput button bits) are pure. `OverlayCoordinator` (started in `StartCustomClient`) follows launch/exit events, opens `OverlayDrawerWindow` (topmost dimmed window, drawer with Achievements / Session / Controllers / Quick Actions tabs, geometric D-pad focus, A/B/LB/RB/Y) for the latest running game, sends `overlay.state`, and returns focus to the game's window on close. Screenshots: `screenshot.trigger`, else `ScreenshotCapture` (GDI on Windows, `grim`/`scrot`/... on Linux) to `Screenshots/{gameId}/` in the data folder.
- Runtime overrides: `LapisRuntimeOverrides` (defaults on Settings → Overlay, per game in Manage → Lapis Runtime via `GameRuntimeManageSection`, and the overlay's Controllers tab) give every game `LAPIS_PRIMARY_CONTROLLER`, `LAPIS_ISOLATE_CONTROLLER` and `LAPIS_UNLOCK_ALL_DLC` (default on) through `BridgeEnvironmentProcessStarter`, over a profile's variables of the same name.
- Developer Options (`Custom/Developer/`): `LapisDeveloperOptions` (`Enabled`, `VerboseLogging`; in `lapis.db`, not `Settings.yml`), its card last on the settings page (`DeveloperOptionsSettingsExtension`: verbose toggle, Test Achievement Toast, live log viewer filtered by `[Bridge]`/`[Launch]`/`[Sync]` with Copy Logs, Clear, Open Log Folder). `DevLogProvider` (an extra `ILoggerProvider` from DI) copies bridge, launch and sync log lines into `LapisDevLog` (last 2,000) by logger category, or by a `[Bridge]`/`[Launch]`/`[Sync]` message prefix. `LapisDevTrace` writes the verbose lines (resolved profile, expanded endpoint, injected env vars, mappings, raw payloads and file scans, match/skip reasons, Lapis API status codes) only while verbose is on; they also go to the log files. While enabled: the bridge status pill beside CLOUD STATUS (`BridgeStatusPillViewModel`, inside `Custom/Views/CloudStatusView`), **Test Unlock** on locked achievement rows (a real unlock, toast and server sync), and **Force Full Resync** in the game menu (`DeveloperMenuExtension`, an `IContextMenuExtension`).
- Linux compatibility (`Custom/Compatibility/`; does nothing off Linux, and its settings card and Manage block are only registered/shown on Linux): `CompatibilityRuntimeScanner` finds runners in Auto's order: `umu-run` (`/usr/bin`, `~/.local/bin`, `PATH`), custom Proton in each Steam root's `compatibilitytools.d` (GE-Proton, newest first; names from `compatibilitytool.vdf` or `version`), Valve's `steamapps/common/Proton*` in every library of `libraryfolders.vdf`, then `wine64`/`wine`. Ids: `umu`, `proton:{folder}`, `wine:{path}`. `LapisCompatibilitySettings` (in `lapis.db`): default runner (`auto`, `native` or an id), prefix root (empty = `{data folder}/prefixes`), DXVK/esync/fsync; per game a runner choice (Manage → Lapis Runtime, `GameCompatibilityView` under the runtime overrides, with Open Prefix, Run winecfg and a two-click Reset Prefix that's refused while the game runs). `CompatibilityLaunchPlanner` (pure): on Linux, ELF and scripts run natively, Windows programs (`MZ`, else extension) go through the runner; a file a server shim already wrapped isn't a Windows program, so it's never wrapped twice. Every runner's prefix is `{root}/{gameId}/pfx` (`STEAM_COMPAT_DATA_PATH={root}/{gameId}` for Proton/umu, `WINEPREFIX=.../pfx` for umu and Wine); Proton runs `proton waitforexitandrun`, or `run` (`PROTON_VERB=run` for umu) when a pipe relay shares the prefix, since `waitforexitandrun`'s `wineserver -w` would wait on the relay's wineserver while the relay waits for the game (`CompatibilityLaunchRequest.RelaysPipes`); Proton-based runners get `STEAM_COMPAT_CLIENT_INSTALL_PATH`, `GAMEID=umu-{appId}` else `0` (AppID from the manifest's Steam external id, `SteamAppId`-style profile variables, or `steam_appid.txt`), and `PROTON_USE_WINED3D`/`PROTON_NO_ESYNC`/`PROTON_NO_FSYNC` when switched off; `WINEDLLOVERRIDES` is merged with `steam_api64=n,b;steam_api=n,b`, which always wins. `BridgeEnvironmentProcessStarter` calls `LapisCompatibility.Plan`/`Apply` after setting the Lapis variables, so they all reach the game.
- Prefix save paths: the SDK expands save paths with the process environment and folds them back on upload, so `PrefixSaveEnvironment` sets `USERPROFILE`, `APPDATA`, `LOCALAPPDATA`, `PROGRAMDATA`, `PUBLIC` (in the spellings save paths use) in the launcher's own environment to the synced game's prefix (`drive_c/users/steamuser/...`, `drive_c/ProgramData`, `drive_c/users/Public`; the Unix user name under plain Wine) and clears them for native games. Activated by a launch and by `PrefixSaveEnvironmentHandler` on `/api/Saves/Game/{id}...` requests (a download asks for the latest first; an exit upload follows its launch); taken back out of every game's own environment. One game's transfer at a time. Paths a `%MyDocuments%`-style special folder expands are not translated (the SDK resolves those before variables).
- Wine pipe relay: when `PredictAsync` (the game's manifest action, read at `GameBeforeLaunchEvent`) says a profile that uses a named pipe will run under Wine, `BridgeRuntime` swaps the profile for `WineBridgeProfile.ForRelay` (each named pipe a Unix socket of the same name, `$XDG_RUNTIME_DIR/{name}.sock`; `{endpoint}` stays `\\.\pipe\{name}` for the game) and records the pairs; the starter runs `WinePipeRelayProcess` per pair (stopped with the run's bridges via `BridgeRuntime.Attach`). The relay is `LANCommander.Custom.WinePipeRelay` (net48, `lapis-pipe-relay.exe`, copied beside the launcher by `Custom/Lapis.props`, and into `{root}/{gameId}/lapis/` before use): it listens on the pipe inside Wine and frames connections over stdio (`O {id}`, `D {id} {line}`, `C {id}`, `RelayFrames`); `WinePipeRelayHost` opens one socket connection per pipe client. Proton/umu relays wait for `pfx/system.reg` and run with `runinprefix` (`PROTON_VERB`, `GAMEID=0`); a relay disposed while starting is stopped by whichever side takes it from `_process`, so none outlives its game. Needs wine-mono in the prefix (Proton ships it). Upstream still hides actions marked Windows-only on Linux unless the server attaches a shim (`GameClient.GetActionsAsync`); actions with no platform reach the starter. Manage → Lapis Runtime's Compatibility block says which actions are hidden and how to fix it (`LapisCompatibility.HiddenActionsNotice`).
- Settings → Integrations: `Custom/Integrations/` via `ISettingsPageExtension` (the launcher's settings page is one list of cards; there's no Advanced section). Shows server status and profile, edits the local override, tests the transport on a private endpoint and previews mappings.
- Diagnostics: `Custom/Diagnostics/DiagnosticsBundle.cs`, the Export Diagnostics Bundle button in Settings → Integrations. A zip of the newest 5 logs (last 2 MB each), the cached default Bridge Profile and local override, the capability handshake, and `Settings.yml` through `DiagnosticsRedactor` (secret-looking keys and blocks, bearer tokens, JWTs, `key=value` secrets, the user's home folder). Saved through the window's file picker, else to `Diagnostics/` in the data folder.
- Tests: `LANCommander.Launcher.Tests/Custom/` (`BridgePayloadMapperTests`, `BuiltInAchievementFormatTests`, `BridgeTransportTests`, `CompatibilityTests`, `DiagnosticsRedactorTests`, `OverlayTelemetryTests`, `OverlayInputAndToastTests`).

## Lapis server (`LANCommander.Server/Custom/`)

- Entry points: `CustomServices.AddCustomServer` (hooked in `Program.cs`), `LapisEndpoints.MapLapisEndpoints` (hooked in `Startup/Endpoints.cs`), `Lapis.props` (hooked at the end of the csproj; references `LANCommander.Custom.Contracts`).
- Data: `Custom/Data/` (`LapisDbContext`, one derived context and migrations folder per engine, `Lapis_` tables, `__EFMigrationsHistory_Lapis`, FKs to upstream `Games`/`Users` through stub entities). Read `Custom/Data/README.md` before changing the model. Before pending Lapis migrations run on SQLite, `LapisDatabaseBackup` copies the database (SQLite online backup) to `Backups/pre-lapis-{LapisVersion}-{yyyyMMdd-HHmmss}.db` under the config folder; if the backup fails the migrations don't run. Server settings Lapis adds live in `Lapis_Settings` (`LapisSettingsService`), not in upstream's `Settings`.
- API: `/api/Custom/...`, routes and DTOs in `LANCommander.Custom.Contracts` (`LapisApi`). Every response has `X-Lapis-Api-Version`; launchers feature-detect with anonymous `GET /api/Custom/Capabilities`. Stock servers answer 200 with their web UI's HTML (the Blazor fallback), not 404, so check the header, not the status.
- Achievements: `Custom/Achievements/`. Schema import from Steam (`ISteamUserStats/GetSchemaForGame/v2`, game's `Steam` external id, key from Settings → Integrations → Steam) or a Goldberg `achievements.json` (upload, zip with images, or found in the game's latest archive; BOMs stripped, UTF-16 decoded; `maxProgress`/`max_progress` or gbe_fork's `progress.max_val`, else the max of the stat it names in a `stats.json` beside it, set `MaxProgress`; Steam's schema has no thresholds and leaves it as it was). Steam icons are tried on each of the Steam Icon CDN Base URLs (`Steam.IconCdnBaseUrls` in `Lapis_Settings`, default Fastly then Akamai) as `{base}/{appId}/{file}`, then the schema's own URL. Icon references (URL or json-relative path) are kept even when the icon couldn't be fetched, so **Upload Icon Assets** (`AchievementIconUploader`: zip or images, matched by reference file name or `{ApiName}`/`{ApiName}_gray`) can fill them later. Icons are files under the default media storage location's `Lapis/Achievements/`, not upstream `Media` rows. Endpoints: `GET /api/Custom/Games/{id}/Achievements`, `POST .../Achievements/Unlock` (idempotent, earliest time wins), `GET /api/Custom/Achievements/{id}/Icon[?variant=gray]`, `POST .../Achievements/Progress` (`AchievementProgressRequest`; capability `achievements.progress`; merged by `AchievementProgressMath` in the contracts: progress never goes back, clamped to `GameAchievement.MaxProgress` or else the reported max; reaching it unlocks at the report's time, earliest kept; stored in `Lapis_UserAchievementProgress`, apart from unlock rows; the list returns `CurrentProgress`/`MaxProgress`), `POST .../Achievements/ImportFromArchive` (admin; the page's From archive import, returns `AchievementArchiveImportResponse` `imported`/`updated`/`total`, 409 when the archive has no `achievements.json`; capability `achievements.archive-import`).
- Goldberg export: `Custom/Achievements/GoldbergSteamSettingsExporter.cs`, `GET /api/Custom/Games/{id}/Achievements/SteamSettings.zip` (admin): a `steam_settings/` folder with `steam_appid.txt`, `achievements.json` (`icon`, `icon_gray` and legacy `icongray`), `achievement_images/` and `configs.user.ini` (`[user::saves] local_save_path=./saves`). 409 when the game has no Steam id.
- Steam provider: `SteamStoreClient` (storesearch, cached appdetails, CDN asset probing) backs `SteamMetadataProvider` (`IMetadataProviderExtension`: lookup by title, AppID or store URL) and `SteamMediaGrabber` (`IMediaGrabberExtension`: cover, hero, logo, header as grid, screenshots, trailers), registered in `CustomServices` so upstream lists them like plugin sources. `Custom/UI/SteamLookupMedia.razor` adds Steam media rows to the lookup's import checklist whenever the fetched game has a Steam id (`CUSTOM:` hooks in `MetadataLookupPanel.razor`).
- Steam trailers: Steam serves them only as HLS (`hls_h264`; no mp4 since 2025). *Linked* trailers are Video media with no file and a Steam `SourceUrl`; `SteamLinkedMediaRedirect` (startup filter) 302s their `/api/Media/{id}/Stream|Download` to Steam (launcher VLC plays HLS; the web preview only where the browser plays HLS). *Downloaded* trailers are remuxed to MP4 by `SteamTrailerRemuxer` with the server's ffmpeg (Settings, Media tools); the media search downloads through a signed, loopback-only `/api/Custom/Steam/TrailerRemux`.
- Steam store: `Custom/Steam/SteamStoreImporter.cs` downloads CDN artwork into upstream `Media` through `MediaService` (cover `library_600x900_2x`, else `library_600x900`; `library_hero` as `Background`; `logo.png`; replacing the existing one of each) and `appdetails` screenshots (deduplicated by source URL), and fills only empty description, release date, developers, publishers and genres (finding companies and genres by name, ignoring case).
- Bridge overrides: `PUT /api/Custom/BridgeProfile?gameId=` (query wins over the body) and `DELETE ...?gameId=`; the game's Lapis tab calls `BridgeProfileService` directly (Blazor Server), the same code the endpoint runs. A game's override always states its transport; an empty endpoint inherits the default's.
- Branding: `wwwroot/custom/` (`lapis.svg`, `lapis.png`, `lapis.ico`, `lapis-wordmark.svg`, `lapis.css`). `CUSTOM:` hooks set the tab title and icon (`UI/App.razor`, `UI/Views/Shared/_Layout*.cshtml`), swap the logos (sidebar, mobile header, login/register/external login, first-time setup), show the Lapis version (`BasicLayout.razor`, `SidebarProfile.razor`, `Settings/Updates.razor`) and point the GitHub link at Lapis (`Social.razor`). `lapis.css` turns off the sidebar logo's rainbow sweep, which was made for upstream's cut-out logo.
- UI: `Custom/UI/SteamIntegration.razor` (`/Settings/Integrations/Steam`, linked from `UI/Shared/MainMenu.razor`), `Custom/UI/GameAchievements.razor` (`/Games/{id}/Achievements`) and `Custom/UI/GameLapis.razor` (`/Games/{id}/Lapis`: Steam store fetch and bridge override), both linked from `GameEditView.razor`'s section menu.
- Tests: `LANCommander.Server.Tests/Custom/` (incl. `LapisVersionTests`: version metadata, update mapping, pre-migration backup).
- The server build runs `npm run package` in `LANCommander.Server` and `LANCommander.Server.UI`; run `npm ci` in both on a fresh clone.

## Architecture

### Launcher

| Project | Role |
|---|---|
| `LANCommander.Launcher` | Avalonia app: `Views/`, `ViewModels/`, UI services in `Services/`; Lapis code in `Custom/` |
| `LANCommander.Launcher.Services` | Library, depot, install, saves, play sessions, Interposer, plugin install |
| `LANCommander.Launcher.Plugins` | UI extension interfaces and `ViewRegistry` |
| `LANCommander.Launcher.Settings` | `Settings.cs` and its sections (`PluginSettings.cs`, `FilterSettings.cs`, `DatabaseSettings.cs`, ...) |
| `LANCommander.Launcher.Data` | Local EF Core database (`LANCommander.db` under the data folder) |
| `LANCommander.SDK` | Server clients, game process execution, plugin loader and events, `AppPaths` |

Startup and DI: `LANCommander.Launcher/Program.cs`, `LANCommander.Launcher/App.axaml.cs` (`ConfigureServices`, `CreateViewRegistry`), `LANCommander.Launcher.Services/Extensions/ServiceCollectionExtensions.cs`.

### Server

| Project | Role |
|---|---|
| `LANCommander.Server` | ASP.NET Core host: `Program.cs`, `Startup/` (one extension per concern: auth, database, Hangfire, SignalR...), `Controllers/`, `Endpoints/`, `Hubs/`, `Jobs/` |
| `LANCommander.Server.UI` | Blazor components and pages |
| `LANCommander.Server.Services` | Business logic |
| `LANCommander.Server.Data` (+ `.SQLite`, `.MySQL`, `.PostgreSQL`) | EF Core model and per-provider migrations |
| `LANCommander.Server.Plugins` | Server plugin extension interfaces (import sources, metadata providers, media grabbers, page embeds, settings) |
| `LANCommander.Server.Settings` | Server settings |

Startup: `LANCommander.Server/Program.cs` calls the `Startup/` extensions in order (`AddSettings`, ..., `AddLANCommanderServices`, `AddDatabase`, then `Build` and the `Use*` calls).

## Navigation and the Depot tab

All paths in this section are under `LANCommander.Launcher/`.

- Tab buttons (Library, Depot, Downloads), hard-coded: `Views/Components/NavRail.axaml`
- Rail instances, content host, footer: `Views/ShellView.axaml` (+ `.axaml.cs`)
- `ShowDepotCommand`, `ShellRail`, `ResolveRail`, `ContentViewTitle`: `ViewModels/ShellViewModel.cs`
- History: `Services/NavigationService.cs`
- Depot home: `Views/DepotView.axaml`, `ViewModels/DepotViewModel.cs`
- Depot browse: `Views/DepotBrowseView.axaml`, `ViewModels/DepotBrowseViewModel.cs`
- Depot rail content: `Views/Components/DepotBrowseLinks.axaml`, `Views/Components/DepotBrowseRail.axaml`
- Depot game page: `ViewModels/DepotGameDetailViewModel.cs` (derives from `GameDetailViewModel`)
- Depot data: `LANCommander.Launcher.Services/DepotService.cs` (repo-root path)

## Game launch and process lifecycle

Entry points:

- Play/Stop: `LANCommander.Launcher/ViewModels/Components/GameActionBarViewModel.cs` (`PlayAsync`, `RunActionAsync`, `StopAsync`)
- Tray: `LANCommander.Launcher/Helpers/TrayIconExtensions.cs` -> `ShellViewModel.RunGameByIdAsync`
- Protocol links: `LANCommander.Launcher/Services/Protocol/ProtocolRequestHandler.cs`
- Download queue: `LANCommander.Launcher/ViewModels/DownloadQueueViewModel.cs`
- The CLI run command in `LANCommander.Launcher.Services/CommandLineService.cs` is commented out and launches nothing.

Flow:

1. `GameService.Run` (`LANCommander.Launcher.Services/GameService.cs`): starts the play session (`PlaySessionService.cs`), writes options to the manifest, calls the SDK, reads options back, ends the session in `finally`.
2. `GameClient.RunAsync` (`LANCommander.SDK/Clients/GameClient.cs`):
   1. name/key change scripts, latest save download, before-start scripts
   2. `GameBeforeLaunchEvent`
   3. run-wrapper script, or `ProcessExecutionContext.ExecuteGameActionAsync` (`LANCommander.SDK/ProcessExecutionContext.cs`), with 30 s keepalives
   4. on exit: save upload, after-stop scripts, `GameAfterExitEvent` (skipped if the launch throws)
3. Process start can be intercepted through `IGameProcessStarter` (`LANCommander.SDK/Abstractions/IGameProcessStarter.cs`), implemented by `LANCommander.Launcher.Services/Interposer/InterposerGameProcessStarter.cs`.

Running state is `GameClient.IsRunning`/`Stop` (a singleton), polled by a timer in `GameActionBarViewModel` (`StartRunningCheck`, `CheckRunningState`). There is no started/stopped UI event; `Custom/CloudSync/CloudSyncTracker.cs` follows the plugin events instead.

## Saves and cloud status

Automatic sync happens inside `GameClient.RunAsync`. `RetryHelper.RetryOnExceptionAsync` swallows the final failure and the SDK only logs it, so failures can't be seen from the SDK's API.

- Transfer logic: `LANCommander.SDK/Clients/SaveClient.cs` (not virtual, can't be decorated)
- Wrapper: `LANCommander.Launcher.Services/SaveService.cs`
- Manual upload/download/delete: Manage dialog "Saves" section, built in `GameActionBarViewModel.cs`; `ViewModels/GameSavesViewModel.cs` and `Views/ManageOverlay.axaml` in the launcher.
- **Lapis cloud status** (`LANCommander.Launcher/Custom/CloudSync/`): `SaveTransferObserverHandler` (added to every `HttpClient` via `ConfigureHttpClientDefaults`) reports `/api/Saves/` results; `CloudSyncTracker` combines them with launch/exit events into Up to date / Syncing / Offline / Error; shown by `Custom/Views/CloudStatusView` in the game page's action bar.
- The footer ring (`ShellViewModel.IsSyncing`, `Views/ShellView.axaml`) is **library import**, not saves.

## Plugin hooks

Loading: `LANCommander.Launcher.Services/Plugins/LauncherPluginBootstrap.cs`, `LANCommander.SDK/Plugins/` (`IPlugin.cs`, `PluginLoaderService.cs`, `IPluginEventBus.cs`). Install/update: `LANCommander.Launcher.Services/Plugins/LauncherPluginService.cs` and `LANCommander.PluginManagement/`. Example: `LANCommander.SamplePlugin/`.

UI extensions are in `LANCommander.Launcher.Plugins/Extensions/`, resolved from DI:

| Interface | Consumed in `LANCommander.Launcher/` |
|---|---|
| `IContextMenuExtension` | `Controls/GameContextMenu.cs` |
| `IFooterExtension` | `Views/ShellView.axaml.cs` |
| `IGameDetailTabExtension` | `Views/GameDetailView.axaml.cs` |
| `IGameManageSectionExtension` | `ViewModels/Components/GameActionBarViewModel.cs` (`AppendPluginSections`) |
| `ISettingsPageExtension` | `Views/SettingsView.axaml.cs` |
| `INavigationPageExtension` | `App.axaml.cs` (`RegisterPluginNavigationViews`) |

`INavigationPageExtension` is **only half wired**: the view is registered, but nothing renders `Label` in `NavRail` or calls `CreateViewModel()`. A custom tab needs a hook in `NavRail.axaml`.

Events (`LANCommander.SDK/Plugins/Events/`): game installing, installed, install failed, uninstalling, uninstalled, before launch, after exit; install queue changed; user logged in, logged out.

## UI fixtures

Debug builds have view fixtures used for visual regression tests; see `LANCommander.Launcher/Fixtures/README.md` before changing screens. `FixtureContext` mirrors `App.ConfigureServices` by hand and does not call `AddCustomClient`, so `Custom/` views must cope with their services being absent (`App.Services?.GetService<T>()` returning null).
