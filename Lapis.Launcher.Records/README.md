# Lapis.Launcher.Records

`records.db`, in the Lapis data folder, is the launcher's only database: each game's record, what's known about it
(metadata, artwork, install state, a server's catalog entry, tools), play sessions, transfer jobs and the launcher's
key/value state. `LANCommander.db` and `lapis.db` are retired: an existing install's copies are imported once (see
**One-time imports**) and never opened again.

## Model (`Models/`)

| Table | What it holds |
|---|---|
| `GameRecords` | Immutable `Id` (the key everything references). Unique `CanonicalId`. `Title`, `SortTitle`, `SchemaVersion`. JSON columns `MultiplayerProfile`, `ProgressionState`, `LegacyImportProfile` and `SaveSyncPolicy` (save sync provider keys in order, or disabled; null for the default), each with its own `SchemaVersion` |
| `GameIdentityAliases` | Canonical ids a record used to have. Unique, and never reused |
| `SourceBindings` | Where a game comes from: `(Provider, Scope, ExternalKey)`, unique. A Lapis server's game is `lapis-server`, the server key (scheme, host and port, lowercase) and the game's lowercase GUID |
| `GameLayers` | `Base` (the install folder, at most one per record) and `Overlay` layers (Stage 3). Each has `Order`, `RootPath`, `Version`, `TreeHash` and `HashedOn` |
| `LocalPlaySessions` | Play sessions (`StartedOn`, `EndedOn`, `DeviceId`, `UserId`): the launcher's own, and a server's (`ServerSessionId`). Not loaded with the record. `GameRecordStore.EndLocalPlaySessionAsync` adds an ended one to `ProgressionState`; one never ended never counts |
| `GameSavePaths`, `GameConfigPaths` | `Path`, `Type` (File/Registry), `IsRegex`, `WorkingDirectory`, `Platforms`, `Source` (`manifest`, `lapispacker`, `server`, `manual`), replaced per source. A merged view only: save sync still follows the install manifest |
| `GameMetadata` | One per record: descriptions, notes, engine, release date, store URL, website, a `Taxonomy` JSON column (developers, publishers, genres, tags, platforms, collections, categories), a `Protection` JSON column (DRM, anti-cheat, the store's notice) and the `Source` it came from. A server writes it; a store page (`IGameMetadataStore.SaveAsync`) only fills gaps |
| `GameArtwork` | Pictures: `Kind` (Poster, Hero, Logo, Header, Icon, Screenshot, Video), the SDK `MediaType`, `LocalPath` (cached file) and `RemoteUrl`. A server's media keep `ServerMediaId`, `FileId` and `Crc32`; a file cached as `{FileId}-{Crc32}` in the media folder gets those too, so the game page's media code finds it |
| `GameInstallations` | One per record: `State`, `InstallDirectory`, installed version (and id), date, `AutoUpdate`, `Options`, `RedistributableOptions`, `ExecutablePath`, `StateDetail` |
| `ServerCatalogEntries` | A server's view of the game, per `(ServerKey, ServerGameId)`: type, install location, `ShowInLibrary`, base game, latest version (and id), option schema, `InLibrary`, external ids and redistributables (JSON), server dates, `ImportedOn` |
| `ServerTools`, `GameToolInstalls` | A server's tools and which are installed for which game |
| `TransferJobs` | `Core`'s `TransferJob`: kind, status, catalog key, record, source, steps, progress, log tail, error, the driver's own state. Active ones come back `Interrupted` after a restart |
| `Lapis_KeyValues`, `Lapis_PendingUnlocks`, `Lapis_AchievementProgress`, `Lapis_ServerProfiles` | The launcher's key/value state (settings, capabilities, cached profiles, server users), achievement queues and server profiles, with `lapis.db`'s columns. `LapisStore` and `ServerProfileStore` use them with plain SQL (text columns, as before) |

Canonical ids (`GameIdentity`) take the form `steam:{AppID}`, `gog:{id}` or `local:{slug}`. Namespaces are
lowercase. A record's canonical id may change (a `local:` id becomes `steam:70`), with the old one kept as an
alias, so nothing should store a canonical id as a foreign key.

## Rules

- **Storage conventions.** Guids are written only through EF (uppercase text). Raw SQL against these tables
  would hit the casing bug fixed in `UppercaseGameExternalIdKeys`. Dates are UTC on the way in and out, enums
  are stored as names, and JSON profiles are compared by value, so unchanged ones are never written back.
- **Migrations** live in this project (`dotnet ef migrations add <Name> --project Lapis.Launcher.Records`).
  `GameRecordStore.MigrateAsync` makes a SQLite online backup (`Backups/records-pre-{migration}-{time}.db`) of
  an existing file before applying pending migrations, and migrates nothing if the backup fails. Connections use a
  private cache and WAL.
- **New children** (bindings, layers, paths) are added with their key unset. A preset Guid on an entity added
  to a tracked parent's collection makes EF issue an UPDATE.

## Library providers (`Providers/ILibraryProvider.cs`, `RecordReconciler`)

Every source of games (this machine's folders, a Lapis server) is an `ILibraryProvider` (`Provider` and `Scope`
as its bindings carry them, `State`, `Capabilities`, `SyncAsync` returning a `LibrarySyncResult`). Providers write
records; the library reads records, never a provider. They share `RecordReconciler`'s rules, applied on one context
per game: `ResolveAsync` (find by binding; else join the record holding the store identity, unless that record
already has a game from the same provider and scope, which gets a `local:` id; else a new record; a `local:` record
moves to its store identity once known, keeping an alias), `TouchBinding`, `ApplyBaseLayer` (removed only when
still at the folder the source put there), `ReplaceSource` and `SaveAsync`.

## Server catalog (`ServerCatalogWriter`)

The library sync (`ImportService` through the launcher's `LauncherGameStore`) and the one-time import write a
server's games through the same code, so a game reads the same however it arrived:

- **Identity:** a binding (`lapis-server`, server key, game GUID), then the store identity (Steam, else GOG; only
  for games shown in the library), then a free `local:` slug. A store id already held by a record with a game from
  the same server gives the new one a `local:` id; the same id from another server links to that record. A
  `local:` record moves to its store id once known, keeping an alias.
- **Hidden:** a game that isn't a library game (a mod into its base game's folder, an add-on not shown) is kept,
  hidden, for its install state.
- **Install** (`ApplyInstallAsync`): only the installation row and, for a game in its own folder, the base layer;
  a changed folder or version clears the tree hash. A save from the launcher writes this group only, never the
  catalog fields (`LauncherGameStore.SaveInstallAsync`), so a stale copy can't put old values back.
- **Media:** rows follow the server's list; files are left in the media folder.
- **Play time** (`ProgressionState`) is the sum of the record's sessions (a server's carry `ServerSessionId`).

## One-time imports (`Import/`)

- **`lapis.db`** (`LapisDbImporter`): run inside `GameRecordStore.MigrateAsync` once migrations are applied. Its
  four tables are copied with `ATTACH`, rows already in records.db winning, then marked `migration:lapis.db`.
- **`LANCommander.db`** (`LegacyDatabaseImporter.ImportOnceAsync`): read only, through plain SQL (its EF model is
  gone), under the server key it was a copy of. Games, metadata, taxonomy, media (cached files found in the media
  folder), install state, the install manifest's save paths, play sessions, library membership, tools and server
  users, in ordinal title order (so `-2`/`-3` suffixes are stable). Marked `migration:LANCommander.db` when no game
  failed. Run at startup when a server is set, and by `LapisServerProvider` when the active server changes.
