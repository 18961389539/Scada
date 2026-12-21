using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddGatewayKeyRotation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "KeyRotationCompletedBy",
                table: "AcquisitionGateway",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "KeyRotationCompletedTs",
                table: "AcquisitionGateway",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KeyRotationStartedBy",
                table: "AcquisitionGateway",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "KeyRotationStartedTs",
                table: "AcquisitionGateway",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "PendingTokenExpiresTs",
                table: "AcquisitionGateway",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "PendingTokenHash",
                table: "AcquisitionGateway",
                type: "TEXT",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "KeyRotationCompletedBy",
                table: "AcquisitionGateway");

            migrationBuilder.DropColumn(
                name: "KeyRotationCompletedTs",
                table: "AcquisitionGateway");

            migrationBuilder.DropColumn(
                name: "KeyRotationStartedBy",
                table: "AcquisitionGateway");

            migrationBuilder.DropColumn(
                name: "KeyRotationStartedTs",
                table: "AcquisitionGateway");

            migrationBuilder.DropColumn(
                name: "PendingTokenExpiresTs",
                table: "AcquisitionGateway");

            migrationBuilder.DropColumn(
                name: "PendingTokenHash",
                table: "AcquisitionGateway");
        }
    }
}
