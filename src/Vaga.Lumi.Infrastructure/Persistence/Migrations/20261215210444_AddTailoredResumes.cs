using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTailoredResumes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ResumeVersions_UserId_Version",
                table: "ResumeVersions");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_ResumeVersions_UserId_Version",
                table: "ResumeVersions",
                columns: new[] { "UserId", "Version" });

            migrationBuilder.CreateTable(
                name: "TailoredResumes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    BaseVersion = table.Column<int>(type: "integer", nullable: false),
                    Method = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Matched = table.Column<string[]>(type: "character varying(80)[]", nullable: false),
                    KeptBullets = table.Column<int>(type: "integer", nullable: true),
                    DroppedBullets = table.Column<int>(type: "integer", nullable: true),
                    FileKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FileSize = table.Column<long>(type: "bigint", nullable: true),
                    Failure = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Document = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TailoredResumes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TailoredResumes_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TailoredResumes_ResumeVersions_UserId_BaseVersion",
                        columns: x => new { x.UserId, x.BaseVersion },
                        principalTable: "ResumeVersions",
                        principalColumns: new[] { "UserId", "Version" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TailoredResumes_JobId",
                table: "TailoredResumes",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_TailoredResumes_Pending",
                table: "TailoredResumes",
                column: "RequestedAt",
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_TailoredResumes_UserId_BaseVersion",
                table: "TailoredResumes",
                columns: new[] { "UserId", "BaseVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_TailoredResumes_UserId_JobId_RequestedAt",
                table: "TailoredResumes",
                columns: new[] { "UserId", "JobId", "RequestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TailoredResumes_UserId_RequestedAt",
                table: "TailoredResumes",
                columns: new[] { "UserId", "RequestedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TailoredResumes");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_ResumeVersions_UserId_Version",
                table: "ResumeVersions");

            migrationBuilder.CreateIndex(
                name: "IX_ResumeVersions_UserId_Version",
                table: "ResumeVersions",
                columns: new[] { "UserId", "Version" },
                unique: true);
        }
    }
}
