using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lapis.Launcher.Records.Migrations
{
    /// <inheritdoc />
    public partial class Phase2TransfersAndSaveLineage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempt",
                table: "TransferJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PreviousState",
                table: "TransferJobs",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecordCreated",
                table: "TransferJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SaveLineage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GameRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SaveId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ParentSaveId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    DeviceId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SavedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RecordedOn = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SaveLineage", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SaveLineage_GameRecords_GameRecordId",
                        column: x => x.GameRecordId,
                        principalTable: "GameRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SaveLineage_GameRecordId_RecordedOn",
                table: "SaveLineage",
                columns: new[] { "GameRecordId", "RecordedOn" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SaveLineage");

            migrationBuilder.DropColumn(
                name: "Attempt",
                table: "TransferJobs");

            migrationBuilder.DropColumn(
                name: "PreviousState",
                table: "TransferJobs");

            migrationBuilder.DropColumn(
                name: "RecordCreated",
                table: "TransferJobs");
        }
    }
}
