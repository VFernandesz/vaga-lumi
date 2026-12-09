using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobInterestDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveredAt",
                table: "JobInterests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeliveryAttempts",
                table: "JobInterests",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveryDueAt",
                table: "JobInterests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveryFailure",
                table: "JobInterests",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HiddenDelivered",
                table: "JobInterests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Everything hidden before this migration was hidden only here: the column that says
            // what the provider was told starts false, so each of those rows now differs from it
            // and is a delivery waiting to happen. Queued rather than declared already delivered,
            // because the provider genuinely has not been told — and a row left differing with
            // nothing scheduled would read as a delivery this instance had given up on.
            migrationBuilder.Sql(
                """UPDATE "JobInterests" SET "DeliveryDueAt" = now() WHERE "Hidden";""");

            migrationBuilder.CreateIndex(
                name: "IX_JobInterests_UserId_DeliveryDueAt",
                table: "JobInterests",
                columns: new[] { "UserId", "DeliveryDueAt" },
                filter: "\"DeliveryDueAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_JobInterests_UserId_DeliveryDueAt",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "DeliveredAt",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "DeliveryAttempts",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "DeliveryDueAt",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "DeliveryFailure",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "HiddenDelivered",
                table: "JobInterests");
        }
    }
}
