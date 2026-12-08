<div align="center">

<img src="LANCommander.Launcher/Custom/Assets/lapis.png" alt="Lapis" width="128" height="128" />

# Lapis

**A self-hosted game platform with achievements, an in-game overlay and first-class Linux support.**

[![GitHub Release](https://img.shields.io/github/v/release/omgitsyasir/Lapis?include_prereleases&label=release)](https://github.com/omgitsyasir/Lapis/releases)
[![Commit activity](https://img.shields.io/github/commit-activity/m/omgitsyasir/Lapis)](https://github.com/omgitsyasir/Lapis/commits/dev)
[![License](https://img.shields.io/github/license/omgitsyasir/Lapis)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20Linux%20%7C%20SteamOS-2f6fde)](#-downloads-and-platforms)
[![Based on LANCommander](https://img.shields.io/badge/based%20on-LANCommander-5865f2)](https://github.com/LANCommander/LANCommander)

[Downloads](https://github.com/omgitsyasir/Lapis/releases) · [Features](#-what-lapis-adds) · [Building](#-building) · [Issues](https://github.com/omgitsyasir/Lapis/issues)

</div>

---

Lapis is a game platform you run yourself: a **server** that hosts your library and a **desktop launcher** that installs, launches and tracks your games on Windows, Linux and SteamOS. It is built on [LANCommander](https://github.com/LANCommander/LANCommander) and keeps everything LANCommander does (self-hosted distribution, offline LAN play, cloud saves, scripting, packaging) while adding achievements, an in-game overlay, a Linux compatibility layer, pluggable game integrations and one-click store metadata.

Developed and maintained by **Yasir Mumtaz Soomro** ([@omgitsyasir](https://github.com/omgitsyasir)).

## ✨ At a glance

| | Feature | Windows | Linux / SteamOS |
|---|---|:-:|:-:|
| 🏆 | Achievements with progress bars, offline queue and server sync | ✅ | ✅ |
| 🔔 | Unlock and milestone toasts over the game | ✅ | ✅ |
| 🎮 | In-game overlay drawer (keyboard or controller) | ✅ | ✅ |
| 📡 | Live session telemetry: rich presence, stats, cloud files | ✅ | ✅ |
| 🕹️ | Primary controller pinning and isolation | ✅ | ✅ |
| 🍷 | Windows games through umu-run, GE-Proton, Proton or Wine | — | ✅ |
| 💾 | Cloud saves inside each game's Wine prefix | — | ✅ |
| 🔌 | Bridge Profiles over named pipes, Unix sockets, local HTTP or watched files | ✅ | ✅ |
| 🖼️ | One-click Steam artwork, metadata, achievements and trailers | Server | Server |
| 🧭 | Runs beside a stock LANCommander launcher | ✅ | ✅ |

## 🚀 What Lapis adds

### 🎮 In-game overlay and live telemetry <sup>new in v0.1.4</sup>

- **Toasts over the game**: achievement unlocks and progress milestones (every 25%, configurable) appear as topmost toasts that never take focus (and let clicks through, on Windows). You choose the corner, how long they stay, and whether a chime plays. Secret achievements stay secret.
- **An overlay drawer** opens over the running game with **`Shift+Tab`** (configurable), the controller's **Guide** button or **LB + RB + Back**. Its four tabs are **Achievements**, **Session** (play time, rich presence, live stats, recent cloud file activity), **Controllers** and **Quick Actions**. It can be driven entirely with a controller (D-pad focus, A/B/LB/RB/Y), and focus goes back to the game when it closes.
- **Live v2 telemetry** from games that speak the Lapis bridge protocol (such as Lapis's gbe_fork build): `presence.update`, `presence.clear`, `stat.update` and `cloud.file`. The overlay sends `overlay.state` back, so the game raises `GameOverlayActivated_t` and pauses like it would under Steam.
- **Primary controller pinning and isolation**: choose which pad is player one and optionally hide the others from the game (`LAPIS_PRIMARY_CONTROLLER`, `LAPIS_ISOLATE_CONTROLLER`). Set it per game in Manage → Lapis Runtime, or switch it live from the overlay.
- **Per-game DLC unlock**: `LAPIS_UNLOCK_ALL_DLC` is on by default, with a per-game override.
- **Screenshots**: the overlay asks the game to take a Steamworks screenshot first (`screenshot.trigger`). If nothing answers, Lapis captures the screen itself (GDI on Windows; `grim`, `scrot` and friends on Linux) into `Screenshots/{gameId}/` in its data folder.

<details>
<summary>Input details</summary>

The overlay only listens for input while a game runs (about 60 polls a second). On Windows it reads XInput, including the Guide button through `XInputGetStateEx`. On Linux it reads evdev from `/dev/input`; keyboards there usually need the user in the `input` group for the shortcut to work inside games. All of this is set in Settings → Overlay.

</details>

### 🐧 Linux and SteamOS compatibility layer <sup>new in v0.1.4</sup>

- **Windows `.exe` games just run.** Lapis finds your runners in order: `umu-run`, then custom Proton such as GE-Proton (newest first), then Valve's Proton from every Steam library, then system `wine64`/`wine`. Linux builds and scripts still run natively, and Lapis never wraps a launch that a server-side shim already wrapped.
- **Each game gets its own Wine prefix** under `{data folder}/prefixes/{gameId}/pfx`. Choose the default runner, prefix location, DXVK, esync and fsync in **Settings → Compatibility**. Per game, **Manage → Lapis Runtime** has a runner choice plus Open Prefix, Run winecfg and Reset Prefix.
- **Cloud saves land inside the prefix.** Windows save paths using `%USERPROFILE%`, `%APPDATA%`, `%LOCALAPPDATA%`, `%PROGRAMDATA%` or `%PUBLIC%` are mapped into the game's prefix (`drive_c/users/steamuser/...` under Proton), so a save made on Windows restores where the Proton build looks for it, and the other way round. Paths written with Documents-style special folders (`%MyDocuments%`) aren't translated yet.
- **Achievements and the overlay work under Proton.** A Windows game inside Wine opens a named pipe that a Linux launcher can't serve, so `lapis-pipe-relay.exe` runs in the game's prefix and joins each `\\.\pipe\...` connection to a Linux Unix socket. Native Linux games connect to the Unix socket directly.
- The Steam AppID for Proton fixes (`GAMEID=umu-{appId}`) comes from the game's Steam id, its profile or `steam_appid.txt`. `steam_api(64).dll` overrides are always set so gbe_fork wins over Wine's built-in stubs.

<details>
<summary>Good to know on Linux</summary>

- The launcher hides actions marked Windows-only unless the server attaches a compatibility shim; this is LANCommander's own filter. Leave a Windows action's platforms empty on the server and Lapis wraps it itself. Manage → Lapis Runtime tells you when a game's actions are hidden.
- The pipe relay needs Mono in the prefix. Proton ships wine-mono; system Wine needs its `wine-mono` package.

</details>

### 🏆 Native, cross-platform achievements

- **Server-side achievement schemas** per game, imported from Steam's Web API or from a Goldberg `achievements.json` (uploaded, zipped with images, or found in the game's own archive). Icons are fetched from Steam's CDN, or you can upload them later.
- **Unlocks and progress from the running game** through a Bridge Profile. Games that count toward an achievement show a progress bar (`18 / 25`), and reaching the maximum unlocks it.
- **Reads emulator files as they are**: NDJSON event streams, Goldberg / gbe_fork `achievements.json`, and CODEX / RUNE / SmartSteamEmu `achievements.ini`.
- **Offline first**: unlocks and progress are queued on the player's machine and synced when the server is reachable. The earliest unlock time wins, and progress never goes backwards.
- An **Achievements tab** on every game page, with Refresh and (in Developer Options) Force Full Resync.
- **Goldberg export**: download a ready `steam_settings/` folder (app id, achievements, images, save path) for any game with a Steam id.

### 🔌 Pluggable game integrations (Bridge Profiles)

- A **Bridge** is how a running game and Lapis talk to each other: reading state (achievements, presence, stats), shaping the launch (environment variables) or moving data.
- A **Bridge Profile** is per-game *data*, authored on the server and cached by the launcher. It says which transport to use (named pipe, Unix socket, local HTTP or watched files), which endpoint, and how to map the game's JSON or INI payloads onto Lapis fields.
- Pipe and socket bridges work both ways: the launcher sends `state.sync` (what's already unlocked) when a game connects, and can push `achievement.unlock`, `overlay.state`, `controller.primary` and `screenshot.trigger`.
- Bridges sit behind one interface, `IGameBridge`, are registered through DI and are identified by stable keys; plugins can add more. Unknown keys are skipped, a bridge that throws is disabled for that session, and **the game always launches**.

<details>
<summary>Environment Lapis gives every game</summary>

| Variable | Purpose |
|---|---|
| `LAPIS_BRIDGE_ENDPOINT` | Where the game's bridge connects (set by the profile) |
| `LAPIS_PLAYER_NAME`, `LAPIS_STEAM_ID` | Player identity (Settings → Player Identity) |
| `LAPIS_SUPPRESS_EMULATOR_OVERLAY` | `1`: Lapis's overlay replaces the emulator's own |
| `LAPIS_PRIMARY_CONTROLLER`, `LAPIS_ISOLATE_CONTROLLER` | Player-one controller, and whether others are hidden |
| `LAPIS_UNLOCK_ALL_DLC` | `1` by default, per game in Manage → Lapis Runtime |

</details>

### 🖼️ One-click Steam artwork and metadata

- Fetch a game's cover, hero background, logo and store screenshots from Steam in one click, and find games in the metadata lookup by title, AppID or store URL.
- Fill empty descriptions, release dates, developers, publishers and genres without touching anything you've already written.
- Steam trailers can be linked (streamed from Steam) or downloaded and remuxed to MP4 with the server's ffmpeg.

### 🧭 Runs beside stock LANCommander

- Its own data folder (`%LocalAppData%\Lapis`, `~/.local/share/Lapis`, `~/Library/Application Support/Lapis`), single-instance lock, tray identity and taskbar id.
- Its own link scheme: `lapis://game/{id}/play` opens Lapis, while `lancommander://` stays with the stock launcher.
- Lapis-only data lives in Lapis-owned tables and migrations. A SQLite database is backed up to `Backups/pre-lapis-{version}-{timestamp}.db` before they change.
- The launcher feature-detects the server: against a stock LANCommander server it keeps working, with Lapis features turned off.

### 🩺 Diagnostics and developer tools

- **Export Diagnostics Bundle** (Settings → Integrations) zips recent logs, the cached Bridge Profile, the server capability handshake and your settings, with tokens, passwords and keys removed.
- **Developer Options** add verbose bridge, launch and sync logging with a live log viewer, a bridge status pill on each game page, Test Unlock and Force Full Resync.

## 🧱 Everything from LANCommander

- **Self-hosted game library** distributed over your local network, no internet required
- **Desktop launcher** with depot storefront, library shelf, download queue, cloud saves, server auto-discovery and offline mode
- **Web dashboard** (ASP.NET Core Blazor) with user management, OpenID Connect, PowerShell scripting hooks, dedicated server management and play session tracking
- **Game packaging** wizard with registry capture and direct publishing (Windows)
- **SDK and plugins** for custom clients, metadata providers and launcher extensions

See the [LANCommander documentation](https://docs.lancommander.app) for the platform underneath.

## 🏗️ Architecture

| Part | Project | What Lapis adds |
|---|---|---|
| Server | `LANCommander.Server` (ASP.NET Core, Blazor, EF Core, Hangfire) | `Custom/`: achievements, Bridge Profiles, Steam import, `/api/Custom/*` |
| Launcher | `LANCommander.Launcher` (Avalonia) | `Custom/`: bridges, achievements, overlay, compatibility layer |
| Contracts | `LANCommander.Custom.Contracts` | Versioned DTOs and routes both halves share |
| Pipe relay | `LANCommander.Custom.WinePipeRelay` (.NET Framework 4.8) | `lapis-pipe-relay.exe`, run inside Wine |
| SDK | `LANCommander.SDK` | Unchanged from upstream |

Launchers feature-detect Lapis servers with `GET /api/Custom/Capabilities` and its `X-Lapis-Api-Version` header, so each side degrades gracefully against a stock counterpart.

## 📦 Downloads and platforms

Each [release](https://github.com/omgitsyasir/Lapis/releases) ships:

| Asset | For |
|---|---|
| `Lapis-win-x64-vX.Y.Z.zip` | The launcher on Windows x64 |
| `Lapis-linux-x64-vX.Y.Z.tar.gz` | The launcher on Linux x64 and SteamOS (keeps executable bits) |
| `ghcr.io/omgitsyasir/lapis-server:vX.Y.Z` | The server as a linux/amd64 Docker image (`latest` follows stable releases) |
| `LANCommander.Launcher-*-x64-v{base}.zip` | The same launchers under the names the server's launcher updater looks for |

Other targets that LANCommander supports (arm64, macOS) build from source.

## 🔢 Versioning

Lapis has its own version beside the LANCommander version it's built on, shown as `Lapis vX.Y.Z (based on LANCommander v2.2.1)` in the launcher's settings, the server's footer and the `X-Lapis-Version` response header. Both come from one place: `LapisVersion` in [`Lapis.Version.props`](Lapis.Version.props), with the base version in `Directory.Build.props`.

The assemblies keep the LANCommander base version, which launchers and servers compare for compatibility. Releases are published to [omgitsyasir/Lapis](https://github.com/omgitsyasir/Lapis/releases) and tagged `lapis-v` plus the Lapis version (`lapis-v0.1.4`), because upstream's own `v0.x`–`v2.x` tags would clash with a bare `v`.

## 🛠️ Building

Requires the .NET 10 SDK, and Node.js for the server's front end.

```powershell
dotnet build LANCommander.Launcher/LANCommander.Launcher.csproj
```

```powershell
cd LANCommander.Server; npm ci; cd ../LANCommander.Server.UI; npm ci; cd ..
dotnet build LANCommander.Server/LANCommander.Server.csproj
```

`pwsh Scripts/build-lapis.ps1` builds the release archives and the Docker image locally into `artifacts/lapis/`.

<details>
<summary>Repository layout and branches</summary>

Project, namespace and assembly names stay `LANCommander.*` so upstream changes keep merging cleanly. Lapis code lives in each project's `Custom/` folder and in the `LANCommander.Custom.*` projects. See [CLAUDE.md](CLAUDE.md) for the layout and the isolation rules.

| Branch | Purpose |
|---|---|
| `main` | Lapis releases |
| `dev` | Active development |
| `lancommander` | Tracks upstream [LANCommander/LANCommander](https://github.com/LANCommander/LANCommander) |

</details>

## 📜 Credits and license

Lapis is developed and maintained by Yasir Mumtaz Soomro.

Lapis is a fork of [LANCommander](https://github.com/LANCommander/LANCommander), by the LANCommander project (Pat Hartl and contributors), and would not exist without their work. LANCommander's code is used under the [MIT License](LICENSE), whose copyright notice is kept intact. Lapis is not affiliated with or endorsed by the LANCommander project; please report Lapis issues on [Lapis's issue tracker](https://github.com/omgitsyasir/Lapis/issues), not upstream's.

The Lapis gem is based on "Crystalize" by [Lorc](https://lorcblog.blogspot.com/) from [game-icons.net](https://game-icons.net), under [CC BY 3.0](https://creativecommons.org/licenses/by/3.0/).

Lapis is licensed under the [MIT License](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
