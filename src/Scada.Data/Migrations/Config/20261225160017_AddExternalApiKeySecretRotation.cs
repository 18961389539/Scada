using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddExternalApiKeySecretRotation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "KeyVersion",
                table: "ExternalApiKey",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<long>(
                name: "PreviousKeyExpiresTs",
                table: "ExternalApiKey",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousKeyHash",
                table: "ExternalApiKey",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalApiKey_PreviousKeyHash",
                table: "ExternalApiKey",
                column: "PreviousKeyHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExternalApiKey_PreviousKeyHash",
                table: "ExternalApiKey");

            migrationBuilder.DropColumn(
                name: "KeyVersion",
                table: "ExternalApiKey");

            migrationBuilder.DropColumn(
                name: "PreviousKeyExpiresTs",
                table: "ExternalApiKey");

            migrationBuilder.DropColumn(
                name: "PreviousKeyHash",
                table: "ExternalApiKey");
        }
    }
}
