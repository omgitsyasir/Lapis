using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lapis.Launcher.Records.Migrations
{
    /// <inheritdoc />
    public partial class ConsolidateLauncherState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ServerSessionId",
                table: "LocalPlaySessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "LocalPlaySessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Hidden",
                table: "GameRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "GameArtwork",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    MediaType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    ServerMediaId = table.Column<Guid>(type: "TEXT", nullable: true),
                    FileId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Crc32 = table.Column<string>(type: "TEXT", maxLength: 8, nullable: true),
                    MimeType = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LocalPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    RemoteUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameArtwork", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameArtwork_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameInstallations",
                columns: table => new
                {
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    InstallDirectory = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    InstalledVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    InstalledVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    InstalledOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AutoUpdate = table.Column<bool>(type: "INTEGER", nullable: false),
                    Options = table.Column<string>(type: "TEXT", nullable: true),
                    RedistributableOptions = table.Column<string>(type: "TEXT", nullable: true),
                    ExecutablePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    StateDetail = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameInstallations", x => x.GameRecordId);
                    table.ForeignKey(
                        name: "FK_GameInstallations_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameMetadata",
                columns: table => new
                {
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    ShortDescription = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Notes = table.Column<string>(type: "TEXT", nullable: true),
                    Engine = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    ReleasedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    StoreUrl = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Website = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Taxonomy = table.Column<string>(type: "TEXT", nullable: false),
                    Protection = table.Column<string>(type: "TEXT", nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    FetchedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameMetadata", x => x.GameRecordId);
                    table.ForeignKey(
                        name: "FK_GameMetadata_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameToolInstalls",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ServerKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ServerGameId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ToolId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Installed = table.Column<bool>(type: "INTEGER", nullable: false),
                    InstallDirectory = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    InstalledVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    InstalledOn = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameToolInstalls", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_AchievementProgress",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    GameId = table.Column<string>(type: "TEXT", nullable: false),
                    ApiName = table.Column<string>(type: "TEXT", nullable: false),
                    CurrentProgress = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    MaxProgress = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    Pending = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_AchievementProgress", x => new { x.UserId, x.GameId, x.ApiName });
                });

            migrationBuilder.CreateTable(
                name: "Lapis_KeyValues",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedOn = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_KeyValues", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_PendingUnlocks",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    GameId = table.Column<string>(type: "TEXT", nullable: false),
                    ApiName = table.Column<string>(type: "TEXT", nullable: false),
                    UnlockedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_PendingUnlocks", x => new { x.UserId, x.GameId, x.ApiName });
                });

            migrationBuilder.CreateTable(
                name: "Lapis_ServerProfiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    ServerKey = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    BaseUrl = table.Column<string>(type: "TEXT", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", nullable: true),
                    Token = table.Column<string>(type: "TEXT", nullable: true),
                    ProxyHeaders = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedOn = table.Column<string>(type: "TEXT", nullable: false),
                    LastConnectedOn = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_ServerProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServerCatalogEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ServerKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ServerGameId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    InstallTo = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ShowInLibrary = table.Column<bool>(type: "INTEGER", nullable: false),
                    BaseGameId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LatestVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    LatestVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OptionSchema = table.Column<string>(type: "TEXT", nullable: true),
                    InLibrary = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExternalIds = table.Column<string>(type: "TEXT", nullable: false),
                    Redistributables = table.Column<string>(type: "TEXT", nullable: false),
                    ServerCreatedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ServerUpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ImportedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerCatalogEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ServerCatalogEntries_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ServerTools",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ServerKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ToolId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", nullable: true),
                    LatestVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    GameIds = table.Column<string>(type: "TEXT", nullable: false),
                    ServerCreatedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ServerUpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ImportedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerTools", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TransferJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    CatalogKey = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SourceKind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    DriverKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SourceLabel = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Destination = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Steps = table.Column<string>(type: "TEXT", nullable: false),
                    BytesDone = table.Column<long>(type: "INTEGER", nullable: false),
                    BytesTotal = table.Column<long>(type: "INTEGER", nullable: true),
                    Progress = table.Column<double>(type: "REAL", nullable: true),
                    BytesPerSecond = table.Column<double>(type: "REAL", nullable: true),
                    LogTail = table.Column<string>(type: "TEXT", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    DriverState = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StartedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    EndedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferJobs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LocalPlaySessions_ServerSessionId",
                table: "LocalPlaySessions",
                column: "ServerSessionId",
                unique: true,
                filter: "\"ServerSessionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GameArtwork_GameRecordId_Kind",
                table: "GameArtwork",
                columns: new[] { "GameRecordId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_GameArtwork_GameRecordId_ServerMediaId",
                table: "GameArtwork",
                columns: new[] { "GameRecordId", "ServerMediaId" },
                unique: true,
                filter: "\"ServerMediaId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GameToolInstalls_ServerKey_ServerGameId_ToolId",
                table: "GameToolInstalls",
                columns: new[] { "ServerKey", "ServerGameId", "ToolId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_ServerProfiles_ServerKey",
                table: "Lapis_ServerProfiles",
                column: "ServerKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServerCatalogEntries_GameRecordId",
                table: "ServerCatalogEntries",
                column: "GameRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_ServerCatalogEntries_ServerKey_ServerGameId",
                table: "ServerCatalogEntries",
                columns: new[] { "ServerKey", "ServerGameId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServerTools_ServerKey_ToolId",
                table: "ServerTools",
                columns: new[] { "ServerKey", "ToolId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TransferJobs_CreatedOn",
                table: "TransferJobs",
                column: "CreatedOn");

            migrationBuilder.CreateIndex(
                name: "IX_TransferJobs_GameRecordId",
                table: "TransferJobs",
                column: "GameRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameArtwork");

            migrationBuilder.DropTable(
                name: "GameInstallations");

            migrationBuilder.DropTable(
                name: "GameMetadata");

            migrationBuilder.DropTable(
                name: "GameToolInstalls");

            migrationBuilder.DropTable(
                name: "Lapis_AchievementProgress");

            migrationBuilder.DropTable(
                name: "Lapis_KeyValues");

            migrationBuilder.DropTable(
                name: "Lapis_PendingUnlocks");

            migrationBuilder.DropTable(
                name: "Lapis_ServerProfiles");

            migrationBuilder.DropTable(
                name: "ServerCatalogEntries");

            migrationBuilder.DropTable(
                name: "ServerTools");

            migrationBuilder.DropTable(
                name: "TransferJobs");

            migrationBuilder.DropIndex(
                name: "IX_LocalPlaySessions_ServerSessionId",
                table: "LocalPlaySessions");

            migrationBuilder.DropColumn(
                name: "ServerSessionId",
                table: "LocalPlaySessions");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "LocalPlaySessions");

            migrationBuilder.DropColumn(
                name: "Hidden",
                table: "GameRecords");
        }
    }
}
