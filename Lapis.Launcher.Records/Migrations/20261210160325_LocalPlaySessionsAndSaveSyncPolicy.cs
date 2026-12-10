using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lapis.Launcher.Records.Migrations
{
    /// <inheritdoc />
    public partial class LocalPlaySessionsAndSaveSyncPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SaveSyncPolicy",
                table: "GameRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LocalPlaySessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedOn = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DeviceId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalPlaySessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocalPlaySessions_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LocalPlaySessions_GameRecordId_StartedOn",
                table: "LocalPlaySessions",
                columns: new[] { "GameRecordId", "StartedOn" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LocalPlaySessions");

            migrationBuilder.DropColumn(
                name: "SaveSyncPolicy",
                table: "GameRecords");
        }
    }
}
