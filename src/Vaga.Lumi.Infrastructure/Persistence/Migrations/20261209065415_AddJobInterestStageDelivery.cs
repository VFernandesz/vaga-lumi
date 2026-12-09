using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobInterestStageDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OutcomeDelivered",
                table: "JobInterests",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StageDelivered",
                table: "JobInterests",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            // Both columns stay null, which is the truthful value: this instance has never told
            // the provider a stage, so the provider's list holds nothing it put there. Every job
            // already on a board is therefore out of line by one stage, and this queues them, so
            // that the first pass after the upgrade catches the backlog up instead of waiting for
            // somebody to touch each card.
            //
            // COALESCE keeps a delivery that is already scheduled where it is: a row waiting out
            // a failed hide must not have its backoff reset by an upgrade. A row that had given
            // up on one does get another chance, which is the right answer for a deploy — the
            // decision was never delivered and nothing about it was wrong.
            migrationBuilder.Sql(
                """
                UPDATE "JobInterests"
                SET "DeliveryDueAt" = COALESCE("DeliveryDueAt", now())
                WHERE "Stage" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OutcomeDelivered",
                table: "JobInterests");

            migrationBuilder.DropColumn(
                name: "StageDelivered",
                table: "JobInterests");

            // The due dates the backfill set are left alone. Which rows they were cannot be told
            // apart from the ones that were already queued, and the older code reads a due row as
            // a hide to reconcile — which it will find nothing to send for, and will clear.
        }
    }
}
