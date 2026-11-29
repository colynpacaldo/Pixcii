using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pixcii.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveAnimation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AsciiContent",
                table: "StudioProjects",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PixelDataBase64",
                table: "StudioProjects",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE "StudioProjects"
                SET "AsciiContent" = (
                        SELECT "AsciiContent"
                        FROM "ArtFrames"
                        WHERE "StudioProjectId" = "StudioProjects"."Id" AND "OrderIndex" = 0
                        ORDER BY "Id"
                        LIMIT 1
                    ),
                    "PixelDataBase64" = (
                        SELECT "PixelDataBase64"
                        FROM "ArtFrames"
                        WHERE "StudioProjectId" = "StudioProjects"."Id" AND "OrderIndex" = 0
                        ORDER BY "Id"
                        LIMIT 1
                    )
                WHERE EXISTS (
                    SELECT 1
                    FROM "ArtFrames"
                    WHERE "StudioProjectId" = "StudioProjects"."Id" AND "OrderIndex" = 0
                );
                """);

            migrationBuilder.DropTable(
                name: "ArtFrames");

            migrationBuilder.DropColumn(
                name: "Fps",
                table: "StudioProjects");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            var idExpression = ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL"
                ? "gen_random_uuid()::text"
                : "lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-4' || substr(hex(randomblob(2)), 2) || '-' || substr('89ab', abs(random()) % 4 + 1, 1) || substr(hex(randomblob(2)), 2) || '-' || hex(randomblob(6)))";

            migrationBuilder.AddColumn<int>(
                name: "Fps",
                table: "StudioProjects",
                type: "INTEGER",
                nullable: false,
                defaultValue: 8);

            migrationBuilder.CreateTable(
                name: "ArtFrames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudioProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AsciiContent = table.Column<string>(type: "TEXT", nullable: true),
                    DurationMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 120),
                    OrderIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    PixelDataBase64 = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArtFrames", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArtFrames_StudioProjects_StudioProjectId",
                        column: x => x.StudioProjectId,
                        principalTable: "StudioProjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArtFrames_StudioProjectId_OrderIndex",
                table: "ArtFrames",
                columns: new[] { "StudioProjectId", "OrderIndex" });

            migrationBuilder.Sql($"""
                INSERT INTO "ArtFrames" ("Id", "StudioProjectId", "AsciiContent", "DurationMs", "OrderIndex", "PixelDataBase64")
                SELECT {idExpression}, "Id", "AsciiContent", 120, 0, "PixelDataBase64"
                FROM "StudioProjects"
                WHERE "AsciiContent" IS NOT NULL OR "PixelDataBase64" IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "AsciiContent",
                table: "StudioProjects");

            migrationBuilder.DropColumn(
                name: "PixelDataBase64",
                table: "StudioProjects");
        }
    }
}
