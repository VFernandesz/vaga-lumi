using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobInterest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JobInterests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tracked = table.Column<bool>(type: "boolean", nullable: false),
                    TrackedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Hidden = table.Column<bool>(type: "boolean", nullable: false),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobInterests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_JobInterests_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_JobId",
                table: "JobInterests",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_UserId_Hidden",
                table: "JobInterests",
                columns: new[] { "UserId", "Hidden" },
                filter: "\"Hidden\"");

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_UserId_JobId",
                table: "JobInterests",
                columns: new[] { "UserId", "JobId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_UserId_Tracked",
                table: "JobInterests",
                columns: new[] { "UserId", "Tracked" },
                filter: "\"Tracked\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobInterests");
        }
    }
}
