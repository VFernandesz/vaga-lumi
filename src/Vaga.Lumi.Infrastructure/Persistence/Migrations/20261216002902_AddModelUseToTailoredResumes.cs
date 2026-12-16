using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddModelUseToTailoredResumes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "InputTokens",
                table: "TailoredResumes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "TailoredResumes",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OutputTokens",
                table: "TailoredResumes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RewrittenBullets",
                table: "TailoredResumes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TokensEstimated",
                table: "TailoredResumes",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InputTokens",
                table: "TailoredResumes");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "TailoredResumes");

            migrationBuilder.DropColumn(
                name: "OutputTokens",
                table: "TailoredResumes");

            migrationBuilder.DropColumn(
                name: "RewrittenBullets",
                table: "TailoredResumes");

            migrationBuilder.DropColumn(
                name: "TokensEstimated",
                table: "TailoredResumes");
        }
    }
}
