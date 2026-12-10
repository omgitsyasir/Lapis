# Lapis.Launcher.Records

`records.db`, in the Lapis data folder, holds Lapis's own record of each game. It sits beside the upstream
`LANCommander.db`, which stays a copy of the server's data and never gets Lapis tables. The records have to
survive that file being deleted, and the launcher becoming server-optional (Stage 2B).

## Model (`Models/`)

| Table | What it holds |
|---|---|
| `GameRecords` | Immutable `Id` (the key everything references). Unique `CanonicalId`. `Title`, `SortTitle`, `SchemaVersion`. JSON columns `MultiplayerProfile`, `ProgressionState`, `LegacyImportProfile` and `SaveSyncPolicy` (save sync provider keys in order, or disabled; null for the default), each with its own `SchemaVersion` |
| `GameIdentityAliases` | Canonical ids a record used to have. Unique, and never reused |
| `SourceBindings` | Where a game comes from: `(Provider, Scope, ExternalKey)`, unique. A Lapis server's game is `lapis-server`, the server key (scheme, host and port, lowercase) and the game's lowercase GUID |
| `GameLayers` | `Base` (the install folder, at most one per record) and `Overlay` layers (Stage 3). Each has `Order`, `RootPath`, `Version`, `TreeHash` and `HashedOn` |
| `LocalPlaySessions` | Sessions the launcher ran itself (`StartedOn`, `EndedOn`, `DeviceId`), for games no server records sessions for. Not loaded with the record. `GameRecordStore.EndLocalPlaySessionAsync` adds an ended one to `ProgressionState`; one never ended never counts |
| `GameSavePaths`, `GameConfigPaths` | `Path`, `Type` (File/Registry), `IsRegex`, `WorkingDirectory`, `Platforms`, `Source` (`manifest`, `lapispacker`, `server`, `manual`), replaced per source. A merged view only: save sync still follows the install manifest |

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

## Adoption from `LANCommander.db` (`LegacyGameAdopter`)

The adopter is idempotent and keyed by binding, never by title. It reads `LANCommander.db` and never writes to
it. The launcher runs it as the server's library provider (`Custom/Library/LapisServerProvider.cs`, through
`LibrarySyncCoordinator`) after upstream's startup has migrated `LANCommander.db`, and again after installs,
uninstalls, sign-ins and a change of active server.

- **Which games:** main games, plus games that install to their own folder and show in the library.
- **Order:** games are taken in ordinal title order, then id, so `-2`/`-3` suffixes are stable.
- **Canonical id:** Steam id, else GOG, else a free `local:` slug. If a store id is already held by a record
  with a game from the same server, the new game gets a `local:` id instead. The same id from another server
  links to the existing record.
- **The base layer** follows the install. A changed folder or version clears its tree hash. It's removed on
  uninstall only if it's still the folder the adopter put there.
- **Manifest save paths** are replaced while the game is installed and kept when it isn't.
- **Play time** (`ProgressionState`) is upstream's sessions plus the record's ended `LocalPlaySessions`: the same sum
  ending a local session adds, so adopting again changes nothing.
