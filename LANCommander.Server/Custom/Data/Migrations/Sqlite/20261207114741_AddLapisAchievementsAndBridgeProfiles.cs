using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LANCommander.Server.Custom.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddLapisAchievementsAndBridgeProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Lapis_BridgeProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    Transport = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    EndpointName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    FieldMappingsJson = table.Column<string>(type: "TEXT", nullable: false),
                    EnvironmentVariablesJson = table.Column<string>(type: "TEXT", nullable: false),
                    BridgesJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_BridgeProfiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_BridgeProfiles_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_GameAchievements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ApiName = table.Column<string>(type: "TEXT", maxLength: 191, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Hidden = table.Column<bool>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    IconFileId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IconGrayFileId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IconStorageLocationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IconMimeType = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    IconSourceUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    IconGraySourceUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    CreatedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_GameAchievements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_GameAchievements_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_Settings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: true),
                    UpdatedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_Settings", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_UserAchievements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameAchievementId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UnlockedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_UserAchievements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_UserAchievements_Lapis_GameAchievements_GameAchievementId",
                        column: x => x.GameAchievementId,
                        principalTable: "Lapis_GameAchievements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Lapis_UserAchievements_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_BridgeProfiles_GameId",
                table: "Lapis_BridgeProfiles",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_GameAchievements_GameId_ApiName",
                table: "Lapis_GameAchievements",
                columns: new[] { "GameId", "ApiName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_UserAchievements_GameAchievementId",
                table: "Lapis_UserAchievements",
                column: "GameAchievementId");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_UserAchievements_UserId_GameAchievementId",
                table: "Lapis_UserAchievements",
                columns: new[] { "UserId", "GameAchievementId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Lapis_BridgeProfiles");

            migrationBuilder.DropTable(
                name: "Lapis_Settings");

            migrationBuilder.DropTable(
                name: "Lapis_UserAchievements");

            migrationBuilder.DropTable(
                name: "Lapis_GameAchievements");
        }
    }
}
