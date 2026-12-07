# Lapis

![GitHub Release](https://img.shields.io/github/v/release/omgitsyasir/Lapis?include_prereleases)
![GitHub commit activity](https://img.shields.io/github/commit-activity/m/omgitsyasir/Lapis)
![GitHub License](https://img.shields.io/github/license/omgitsyasir/Lapis)
![Based on LANCommander](https://img.shields.io/badge/based%20on-LANCommander-5865f2)

**A self-hosted game platform with achievements, game integrations and a launcher of its own.**

Lapis is a game platform you run yourself: a server that hosts your library and a desktop launcher that installs, launches and tracks your games across Windows, Linux and macOS. It is built on [LANCommander](https://github.com/LANCommander/LANCommander) and keeps everything LANCommander does (self-hosted distribution, offline LAN play, cloud saves, scripting, packaging) while adding achievements, pluggable game integrations and one-click store metadata.

Developed and maintained by **Yasir Mumtaz Soomro** ([@omgitsyasir](https://github.com/omgitsyasir)).

## What Lapis adds

### Native, cross-platform achievements
- **Server-side achievement schemas** per game, imported from Steam's Web API or from a Goldberg `achievements.json` (upload, zip with images, or found in the game's own archive)
- **Unlocks from the running game** through a Bridge Profile, delivered over named pipes, Unix sockets, local HTTP or watched files, so the same setup works on Windows, Linux and SteamOS
- **Offline first**: unlocks are queued on the player's machine and synced when the server is reachable; the earliest unlock time wins
- **In-launcher toasts** and an Achievements tab with progress on every game page
- **Goldberg export**: download a ready `steam_settings/` folder (app id, achievements, images, save path) for any game with a Steam id

### Pluggable game integrations (`IGameBridge`)
- A **Bridge** is how a running game and Lapis talk: reading state (achievements, presence, match results), shaping the launch (environment variables, arguments), or moving data
- A **Bridge Profile** is per-game *data*, authored on the server and cached by the launcher: which transport, which endpoint, how to map the game's JSON or INI payloads onto Lapis fields
- Bridges are implementations behind one interface, `IGameBridge`, registered through DI and identified by stable keys; plugins can add more. Unknown keys are skipped, a throwing bridge is disabled for that session, and the game always launches
- Players can override a profile locally (Settings → Integrations), test the transport on a private endpoint and preview their mappings

### One-click Steam artwork and metadata
- Fetch a game's cover, hero background, logo and store screenshots from Steam's CDN in one click
- Fill empty descriptions, release dates, developers, publishers and genres without touching what you've already written

### Runs beside stock LANCommander
- Its own data folder (`%LocalAppData%\Lapis`, `~/.local/share/Lapis`, `~/Library/Application Support/Lapis`), single-instance lock, tray identity and taskbar id
- Its own link scheme: `lapis://game/{id}/play` opens Lapis while `lancommander://` stays with the stock launcher
- Lapis-only data lives in Lapis-owned tables and migrations; a SQLite database is backed up to `Backups/pre-lapis-{version}-{timestamp}.db` before they change
- The launcher feature-detects the server: against a stock LANCommander server it keeps working, with Lapis features off

### Diagnostics
- **Export Diagnostics Bundle** (Settings → Integrations) zips recent logs, the cached Bridge Profile, the server capability handshake and your settings with tokens, passwords and keys removed

## Everything from LANCommander

- **Self-hosted game library** distributed over your local network, no internet required
- **Desktop launcher** with depot storefront, library shelf, download queue, cloud saves, server auto-discovery and offline mode
- **Web dashboard** (ASP.NET Core Blazor) with user management, OpenID Connect, PowerShell scripting hooks, dedicated server management and play session tracking
- **Game packaging** wizard with registry capture and direct publishing (Windows)
- **SDK and plugins** for custom clients, metadata providers and launcher extensions

See the [LANCommander documentation](https://docs.lancommander.app) for the platform underneath.

| Component | Windows | Linux | macOS |
|-----------|:-------:|:-----:|:-----:|
| Server    | x64, arm64 | x64, arm64 | x64, arm64 |
| Launcher  | x64, arm64 | x64, arm64 | x64, arm64 |

## Versioning

Lapis has its own version beside the LANCommander version it's built on, shown as `Lapis v0.1.0 (based on LANCommander v2.2.1)` in the launcher's settings, the server's footer and the `X-Lapis-Version` response header. Both come from one place: `LapisVersion` in [`Lapis.Version.props`](Lapis.Version.props), with the base version in `Directory.Build.props`.

The assemblies keep the LANCommander base version, which launchers and servers compare for compatibility. Releases are published to [omgitsyasir/Lapis](https://github.com/omgitsyasir/Lapis/releases), tagged `lapis-v` plus the Lapis version (`lapis-v0.1.1`; upstream's own `v0.x`–`v2.x` tags would clash with a bare `v`).

## Building

Requires the .NET 10 SDK, and Node.js for the server's front end.

```powershell
dotnet build LANCommander.Launcher/LANCommander.Launcher.csproj
```

```powershell
cd LANCommander.Server; npm ci; cd ../LANCommander.Server.UI; npm ci; cd ..
dotnet build LANCommander.Server/LANCommander.Server.csproj
```

Project, namespace and assembly names stay `LANCommander.*` so upstream changes keep merging cleanly; Lapis code lives in each project's `Custom/` folder and in `LANCommander.Custom.*` projects. See [CLAUDE.md](CLAUDE.md) for the layout and the isolation rules.

### Branches

| Branch | Purpose |
|---|---|
| `main` | Lapis releases |
| `dev` | Active development |
| `lancommander` | Tracks upstream [LANCommander/LANCommander](https://github.com/LANCommander/LANCommander) |

## Credits and license

Lapis is developed and maintained by Yasir Mumtaz Soomro.

Lapis is a fork of [LANCommander](https://github.com/LANCommander/LANCommander), by the LANCommander project (Pat Hartl and contributors), and would not exist without their work. LANCommander's code is used under the [MIT License](LICENSE), whose copyright notice is kept intact. Lapis is not affiliated with or endorsed by the LANCommander project; please report Lapis issues on [Lapis's issue tracker](https://github.com/omgitsyasir/Lapis/issues), not upstream's.

Lapis is licensed under the [MIT License](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
