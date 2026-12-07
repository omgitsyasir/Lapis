# Lapis server data

Lapis-owned tables live here, apart from upstream's `DatabaseContext` and its migrations
(`LANCommander.Server.Data.*`), so upstream merges never conflict with them.

- Tables are prefixed `Lapis_`; migration history is `__EFMigrationsHistory_Lapis`.
- `LapisDbContext` holds the model. EF Core finds migrations by context type, so each engine has a
  derived context (`LapisSqliteDbContext`, `LapisMySqlDbContext`, `LapisPostgreSqlDbContext`) with its
  own folder under `Migrations/`.
- Foreign keys to upstream's `Games` and `Users` go through stub entities excluded from migrations.
  Never add columns to upstream tables.
- `LapisDatabase` builds the context for whatever engine the server runs on and applies pending
  Lapis migrations once, after upstream's (at startup through `LapisDatabaseStartup`, and before
  first use). Services always get contexts from `LapisDatabase.CreateAsync`.
- DateTimes are stored and read as UTC on every engine.

## Adding a migration

Change the model, then add a migration for **all three** engines with the same name
(`dotnet tool install dotnet-ef --version 9.0.19` if needed):

```powershell
$p = "LANCommander.Server/LANCommander.Server.csproj"
dotnet ef migrations add <Name> --project $p --startup-project $p --context LapisSqliteDbContext --output-dir Custom/Data/Migrations/Sqlite --namespace LANCommander.Server.Custom.Data.Migrations.Sqlite
dotnet ef migrations add <Name> --no-build --project $p --startup-project $p --context LapisMySqlDbContext --output-dir Custom/Data/Migrations/MySql --namespace LANCommander.Server.Custom.Data.Migrations.MySql
dotnet ef migrations add <Name> --no-build --project $p --startup-project $p --context LapisPostgreSqlDbContext --output-dir Custom/Data/Migrations/PostgreSql --namespace LANCommander.Server.Custom.Data.Migrations.PostgreSql
```

The design-time factories in `LapisDesignTimeFactories.cs` need no database.

Each engine's `*ModelSnapshot.cs` belongs beside its migrations in `Migrations/<Engine>/`. EF derives a new snapshot's
folder from its namespace, which once put them under `LANCommander.Server/LANCommander/Server/...`; move them
back if that happens, and check `git status` shows every new file (this folder is unignored in `.gitignore`).
`LANCommander.Server.Tests/Custom/LapisDataTests.cs` fails if any engine's snapshot is behind the model.
