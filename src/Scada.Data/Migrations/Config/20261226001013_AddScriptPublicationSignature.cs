using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddScriptPublicationSignature : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ApprovalStatus",
                table: "CalcJobPublications",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LibraryHash",
                table: "CalcJobPublications",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ScriptHash",
                table: "CalcJobPublications",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Signature",
                table: "CalcJobPublications",
                type: "TEXT",
                maxLength: 2048,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SigningKeyId",
                table: "CalcJobPublications",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApprovalStatus",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "LibraryHash",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "ScriptHash",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "Signature",
                table: "CalcJobPublications");

            migrationBuilder.DropColumn(
                name: "SigningKeyId",
                table: "CalcJobPublications");
        }
    }
}
