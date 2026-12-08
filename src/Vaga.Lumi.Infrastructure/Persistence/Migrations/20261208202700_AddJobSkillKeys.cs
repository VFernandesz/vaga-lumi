using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vaga.Lumi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobSkillKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Jobs_Skills",
                table: "Jobs");

            migrationBuilder.AddColumn<string[]>(
                name: "SkillKeys",
                table: "Jobs",
                type: "character varying(80)[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_SkillKeys",
                table: "Jobs",
                column: "SkillKeys")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Jobs_SkillKeys",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "SkillKeys",
                table: "Jobs");

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_Skills",
                table: "Jobs",
                column: "Skills")
                .Annotation("Npgsql:IndexMethod", "gin");
        }
    }
}
