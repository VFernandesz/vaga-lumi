using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobInterestPipeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                table: "JobInterests",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "JobInterests",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StageSince",
                table: "JobInterests",
                type: "timestamp with time zone",
                nullable: true);

            // Every job that was followed is now a job at the first stage, since it last
            // changed. The alternative — leaving the stage null and the follow lost — would
            // quietly empty somebody's list, and the column it replaces says exactly this much
            // and no more: followed, with no idea what stage the process was at.
            migrationBuilder.Sql(
                """
                UPDATE "JobInterests"
                SET "Stage" = 'Saved',
                    "StageSince" = COALESCE("TrackedAt", "CreatedAt")
                WHERE "Tracked";
                """);

            migrationBuilder.DropIndex(
                name: "IX_JobInterests_UserId_Tracked",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "Tracked",
                table: "JobInterests");

            migrationBuilder.CreateTable(
                name: "JobInterestEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobInterestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    FromStage = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ToStage = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobInterestEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_JobInterestEvents_JobInterests_JobInterestId",
                        column: x => x.JobInterestId,
                        principalTable: "JobInterests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_UserId_Stage",
                table: "JobInterests",
                columns: new[] { "UserId", "Stage" },
                filter: "\"Stage\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_JobInterestEvents_JobInterestId_OccurredAt_Id",
                table: "JobInterestEvents",
                columns: new[] { "JobInterestId", "OccurredAt", "Id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_JobInterestEvents_UserId_OccurredAt",
                table: "JobInterestEvents",
                columns: new[] { "UserId", "OccurredAt" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobInterestEvents");

            migrationBuilder.DropIndex(
                name: "IX_JobInterests_UserId_Stage",
                table: "JobInterests");

            migrationBuilder.AddColumn<bool>(
                name: "Tracked",
                table: "JobInterests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Back to the one bit the old column held. Which stage a process had reached is lost,
            // which is what going back means here: the column cannot hold it.
            migrationBuilder.Sql(
                """UPDATE "JobInterests" SET "Tracked" = "Stage" IS NOT NULL;""");

            migrationBuilder.DropColumn(
                name: "Outcome",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "Stage",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "StageSince",
                table: "JobInterests");

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_UserId_Tracked",
                table: "JobInterests",
                columns: new[] { "UserId", "Tracked" },
                filter: "\"Tracked\"");
        }
    }
}
