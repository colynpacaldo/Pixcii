using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pixcii.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropProjectReactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectReactions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectReactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudioProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReactionType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectReactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectReactions_StudioProjects_StudioProjectId",
                        column: x => x.StudioProjectId,
                        principalTable: "StudioProjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectReactions_StudioProjectId_ReactionType",
                table: "ProjectReactions",
                columns: new[] { "StudioProjectId", "ReactionType" });
        }
    }
}
