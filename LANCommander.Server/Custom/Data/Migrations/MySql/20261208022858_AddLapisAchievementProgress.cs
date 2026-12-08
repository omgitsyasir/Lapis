using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LANCommander.Server.Custom.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class AddLapisAchievementProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxProgress",
                table: "Lapis_GameAchievements",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "Lapis_UserAchievementProgress",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    GameAchievementId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CurrentProgress = table.Column<int>(type: "int", nullable: false),
                    MaxProgress = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_UserAchievementProgress", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_UserAchievementProgress_Lapis_GameAchievements_GameAch~",
                        column: x => x.GameAchievementId,
                        principalTable: "Lapis_GameAchievements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Lapis_UserAchievementProgress_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_UserAchievementProgress_GameAchievementId",
                table: "Lapis_UserAchievementProgress",
                column: "GameAchievementId");

            migrationBuilder.CreateIndex(
                name: "IX_Lapis_UserAchievementProgress_UserId_GameAchievementId",
                table: "Lapis_UserAchievementProgress",
                columns: new[] { "UserId", "GameAchievementId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Lapis_UserAchievementProgress");

            migrationBuilder.DropColumn(
                name: "MaxProgress",
                table: "Lapis_GameAchievements");
        }
    }
}
