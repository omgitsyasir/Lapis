using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LANCommander.Server.Custom.Data.Migrations.PostgreSql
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
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "Lapis_UserAchievementProgress",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    GameAchievementId = table.Column<Guid>(type: "uuid", nullable: false),
                    CurrentProgress = table.Column<int>(type: "integer", nullable: false),
                    MaxProgress = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_UserAchievementProgress", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Lapis_UserAchievementProgress_Lapis_GameAchievements_GameAc~",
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
                });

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
