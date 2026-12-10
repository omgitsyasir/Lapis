using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lapis.Launcher.Records.Migrations
{
    /// <inheritdoc />
    public partial class InitialRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GameRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CanonicalId = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SortTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    MultiplayerProfile = table.Column<string>(type: "TEXT", nullable: true),
                    ProgressionState = table.Column<string>(type: "TEXT", nullable: true),
                    LegacyImportProfile = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameConfigPaths",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    Type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    WorkingDirectory = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    IsRegex = table.Column<bool>(type: "INTEGER", nullable: false),
                    Platforms = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameConfigPaths", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameConfigPaths_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameIdentityAliases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CanonicalId = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    RecordedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameIdentityAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameIdentityAliases_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameLayers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Order = table.Column<int>(type: "INTEGER", nullable: false),
                    RootPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Version = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    TreeHash = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    HashedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLayers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameLayers_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GameSavePaths",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    Type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    WorkingDirectory = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    IsRegex = table.Column<bool>(type: "INTEGER", nullable: false),
                    Platforms = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameSavePaths", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GameSavePaths_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SourceBindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ExternalKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    FirstSeenOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSeenOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceBindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceBindings_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameConfigPaths_GameRecordId_Source",
                table: "GameConfigPaths",
                columns: new[] { "GameRecordId", "Source" });

            migrationBuilder.CreateIndex(
                name: "IX_GameIdentityAliases_CanonicalId",
                table: "GameIdentityAliases",
                column: "CanonicalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameIdentityAliases_GameRecordId",
                table: "GameIdentityAliases",
                column: "GameRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_GameLayers_GameRecordId_Base",
                table: "GameLayers",
                column: "GameRecordId",
                unique: true,
                filter: "\"Kind\" = 'Base'");

            migrationBuilder.CreateIndex(
                name: "IX_GameLayers_GameRecordId_Name",
                table: "GameLayers",
                columns: new[] { "GameRecordId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameRecords_CanonicalId",
                table: "GameRecords",
                column: "CanonicalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameSavePaths_GameRecordId_Source",
                table: "GameSavePaths",
                columns: new[] { "GameRecordId", "Source" });

            migrationBuilder.CreateIndex(
                name: "IX_SourceBindings_GameRecordId",
                table: "SourceBindings",
                column: "GameRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_SourceBindings_Provider_Scope_ExternalKey",
                table: "SourceBindings",
                columns: new[] { "Provider", "Scope", "ExternalKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameConfigPaths");

            migrationBuilder.DropTable(
                name: "GameIdentityAliases");

            migrationBuilder.DropTable(
                name: "GameLayers");

            migrationBuilder.DropTable(
                name: "GameSavePaths");

            migrationBuilder.DropTable(
                name: "SourceBindings");

            migrationBuilder.DropTable(
                name: "GameRecords");
        }
    }
}
