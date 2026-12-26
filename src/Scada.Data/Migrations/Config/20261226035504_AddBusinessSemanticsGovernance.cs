using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddBusinessSemanticsGovernance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BusinessRuleVersion",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Domain = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: "active"),
                    DefinitionJson = table.Column<string>(type: "TEXT", nullable: false),
                    DefinitionHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CalendarVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    EffectiveFromTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EffectiveToTs = table.Column<long>(type: "INTEGER", nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessRuleVersion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FactoryCalendarVersion",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    ShiftsJson = table.Column<string>(type: "TEXT", nullable: false),
                    DefinitionHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FactoryCalendarVersion", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BusinessRuleVersion_Domain_Scope_Status",
                table: "BusinessRuleVersion",
                columns: new[] { "Domain", "Scope", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_BusinessRuleVersion_Domain_Scope_Version",
                table: "BusinessRuleVersion",
                columns: new[] { "Domain", "Scope", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FactoryCalendarVersion_CreatedTs",
                table: "FactoryCalendarVersion",
                column: "CreatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_FactoryCalendarVersion_Version",
                table: "FactoryCalendarVersion",
                column: "Version",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BusinessRuleVersion");

            migrationBuilder.DropTable(
                name: "FactoryCalendarVersion");
        }
    }
}
