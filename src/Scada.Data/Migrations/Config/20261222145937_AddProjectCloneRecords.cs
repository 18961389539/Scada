using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddProjectCloneRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectCloneRecord",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PackId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PackVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    PackSource = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    PackChecksum = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ParametersJson = table.Column<string>(type: "TEXT", nullable: false),
                    MappingJson = table.Column<string>(type: "TEXT", nullable: false),
                    SafetyJson = table.Column<string>(type: "TEXT", nullable: false),
                    VersionId = table.Column<int>(type: "INTEGER", nullable: true),
                    Operator = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectCloneRecord", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectCloneRecord_PackId_PackVersion",
                table: "ProjectCloneRecord",
                columns: new[] { "PackId", "PackVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectCloneRecord_VersionId",
                table: "ProjectCloneRecord",
                column: "VersionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectCloneRecord");
        }
    }
}
