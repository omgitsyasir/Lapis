using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lapis.Launcher.Records.Migrations
{
    /// <inheritdoc />
    public partial class Phase3Extensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Lapis_ExtensionApprovals",
                columns: table => new
                {
                    ApprovalKey = table.Column<string>(type: "TEXT", nullable: false),
                    PublisherKey = table.Column<string>(type: "TEXT", nullable: false),
                    ApprovedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_ExtensionApprovals", x => x.ApprovalKey);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_Extensions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsExecutable = table.Column<bool>(type: "INTEGER", nullable: false),
                    Folder = table.Column<string>(type: "TEXT", nullable: false),
                    SourceKey = table.Column<string>(type: "TEXT", nullable: false),
                    PublisherKey = table.Column<string>(type: "TEXT", nullable: true),
                    InstalledOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_Extensions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Lapis_TrustedPublishers",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    AddedOn = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lapis_TrustedPublishers", x => x.Key);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Lapis_ExtensionApprovals");

            migrationBuilder.DropTable(
                name: "Lapis_Extensions");

            migrationBuilder.DropTable(
                name: "Lapis_TrustedPublishers");
        }
    }
}
