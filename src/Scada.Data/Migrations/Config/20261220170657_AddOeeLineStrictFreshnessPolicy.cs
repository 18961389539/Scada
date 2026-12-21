using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddOeeLineStrictFreshnessPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CountFreshnessSec",
                table: "ProductionLine",
                type: "INTEGER",
                nullable: false,
                defaultValue: 120);

            migrationBuilder.AddColumn<long>(
                name: "CounterModulus",
                table: "ProductionLine",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "StateFreshnessSec",
                table: "ProductionLine",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<bool>(
                name: "StateMapStrict",
                table: "ProductionLine",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CountFreshnessSec",
                table: "ProductionLine");

            migrationBuilder.DropColumn(
                name: "CounterModulus",
                table: "ProductionLine");

            migrationBuilder.DropColumn(
                name: "StateFreshnessSec",
                table: "ProductionLine");

            migrationBuilder.DropColumn(
                name: "StateMapStrict",
                table: "ProductionLine");
        }
    }
}
