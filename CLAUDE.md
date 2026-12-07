# CLAUDE.md

Fork of `LANCommander/LANCommander` (`upstream`); `origin` is `omgitsyasir/LANCommander`. Custom client work lives on `feat/custom-client`, and `main` is the PR base.

## Build

```powershell
dotnet build LANCommander.Launcher/LANCommander.Launcher.csproj
```

.NET 10, Avalonia, CommunityToolkit.Mvvm. NuGet vulnerability warnings are expected. Tests are in `LANCommander.Launcher.Tests` and `LANCommander.Launcher.Services.Tests`.

## Fork isolation rules (keep rebases clean)

1. New code goes in `LANCommander.Launcher/Custom/` (create it when first needed), namespace `LANCommander.Launcher.Custom`. The SDK-style csproj picks up `.cs` and `.axaml` there without edits.
2. Prefer, in order: a plugin extension interface, DI registration/replacement, `IViewRegistry`, and only then an edit to an upstream file.
3. Register everything through one entry point (e.g. `Custom/CustomServices.cs`), called by one line in `App.ConfigureServices` (`App.axaml.cs`) before `services.AddLauncherPlugins()`, which must stay last.
4. An unavoidable upstream edit is a small hook into `Custom/`, marked `// CUSTOM:` (`<!-- CUSTOM: -->` in XAML). No logic, reformatting, renames or moves in upstream files.
5. Avoid changing `LANCommander.SDK`, the Services, Plugins and Settings projects, and `Directory.*.props`. Keep upstream-worthy fixes in separate commits.

## Architecture

| Project | Role |
|---|---|
| `LANCommander.Launcher` | Avalonia app: `Views/`, `ViewModels/`, UI services in `Services/` |
| `LANCommander.Launcher.Services` | Library, depot, install, saves, play sessions, Interposer, plugin install |
| `LANCommander.Launcher.Plugins` | UI extension interfaces and `ViewRegistry` |
| `LANCommander.Launcher.Settings` | `Settings.cs` and its sections (`PluginSettings.cs`, `FilterSettings.cs`, ...) |
| `LANCommander.SDK` | Server clients, game process execution, plugin loader and events |
| `LANCommander.Launcher.Data` | Local EF Core database |

Startup and DI: `LANCommander.Launcher/Program.cs`, `LANCommander.Launcher/App.axaml.cs` (`ConfigureServices`, `CreateViewRegistry`), `LANCommander.Launcher.Services/Extensions/ServiceCollectionExtensions.cs`.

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

Running state is `GameClient.IsRunning`/`Stop`, polled by a timer in `GameActionBarViewModel` (`StartRunningCheck`, `CheckRunningState`). There is no started/stopped UI event.

## Saves and sync status

**There is no save sync status indicator.** Automatic sync happens silently inside `GameClient.RunAsync` and only logs. A new indicator needs its own state source: the plugin events bracket a launch but do not report transfer success or failure.

- Transfer logic: `LANCommander.SDK/Clients/SaveClient.cs`
- Wrapper: `LANCommander.Launcher.Services/SaveService.cs`
- Manual upload/download/delete: Manage dialog "Saves" section, built in `GameActionBarViewModel.cs`; `ViewModels/GameSavesViewModel.cs` and `Views/ManageOverlay.axaml` in the launcher. Its only status text is "Uploaded" / "Upload failed".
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

Debug builds have view fixtures used for visual regression tests; see `LANCommander.Launcher/Fixtures/README.md` before changing screens.
