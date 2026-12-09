using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LANCommander.Server.Custom.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class AddLapisDevicesAndSaveBranches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Lapis_ClientDevices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    DeviceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Os = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LauncherVersion = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FirstSeen = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastSeen = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_ClientDevices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_ClientDevices_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "Lapis_GameConfigPaths",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    GameId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Type = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Path = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    WorkingDirectory = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsRegex = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Platforms = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Source = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedOn = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedOn = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_GameConfigPaths", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_GameConfigPaths_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "Lapis_PlaySessionDevices",
                columns: table => new
                {
                    PlaySessionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ClientDeviceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_PlaySessionDevices", x => x.PlaySessionId);
                    table.ForeignKey(
                        name: "FK_Lapis_PlaySessionDevices_Lapis_ClientDevices_ClientDeviceId",
                        column: x => x.ClientDeviceId,
                        principalTable: "Lapis_ClientDevices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Lapis_PlaySessionDevices_PlaySessions_PlaySessionId",
                        column: x => x.PlaySessionId,
                        principalTable: "PlaySessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "Lapis_SaveMetadata",
                columns: table => new
                {
                    GameSaveId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ClientDeviceId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ParentSaveId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    BranchStatus = table.Column<int>(type: "int", nullable: false),
                    IsRollback = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    IndexJson = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FileCount = table.Column<int>(type: "int", nullable: false),
                    IndexedOn = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_SaveMetadata", x => x.GameSaveId);
                    table.ForeignKey(
                        name: "FK_Lapis_SaveMetadata_GameSaves_GameSaveId",
                        column: x => x.GameSaveId,
                        principalTable: "GameSaves",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Lapis_SaveMetadata_GameSaves_ParentSaveId",
                        column: x => x.ParentSaveId,
                        principalTable: "GameSaves",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Lapis_SaveMetadata_Lapis_ClientDevices_ClientDeviceId",
                        column: x => x.ClientDeviceId,
                        principalTable: "Lapis_ClientDevices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_ClientDevices_UserId_DeviceId",
                table: "Lapis_ClientDevices",
                columns: new[] { "UserId", "DeviceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_GameConfigPaths_GameId",
                table: "Lapis_GameConfigPaths",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_PlaySessionDevices_ClientDeviceId",
                table: "Lapis_PlaySessionDevices",
                column: "ClientDeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_SaveMetadata_ClientDeviceId",
                table: "Lapis_SaveMetadata",
                column: "ClientDeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_SaveMetadata_ParentSaveId",
                table: "Lapis_SaveMetadata",
                column: "ParentSaveId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Lapis_GameConfigPaths");

            migrationBuilder.DropTable(
                name: "Lapis_PlaySessionDevices");

            migrationBuilder.DropTable(
                name: "Lapis_SaveMetadata");

            migrationBuilder.DropTable(
                name: "Lapis_ClientDevices");
        }
    }
}
