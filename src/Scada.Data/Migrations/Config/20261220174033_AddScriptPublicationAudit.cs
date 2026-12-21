using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddScriptPublicationAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ApprovedTs",
                table: "CalcJobPublications",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Approver",
                table: "CalcJobPublications",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "CompileMs",
                table: "CalcJobPublications",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "LibraryVersions",
                table: "CalcJobPublications",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "PreviousGoodPublicationId",
                table: "CalcJobPublications",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PreviousPublicationId",
                table: "CalcJobPublications",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApprovedTs",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "Approver",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "CompileMs",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "LibraryVersions",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "PreviousGoodPublicationId",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "PreviousPublicationId",
                table: "CalcJobPublications");
        }
    }
}
