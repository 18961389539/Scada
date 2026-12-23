using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddDeliveryManifests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeliveryManifest",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeliveryId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SiteId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ProjectId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ProjectName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ProductVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ConfigVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PackageFormat = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    TemplateVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    BrandVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    LanguagePackVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ContentDigest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GeneratedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    SiteTimeZone = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GeneratedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryManifest", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryManifest_DeliveryId",
                table: "DeliveryManifest",
                column: "DeliveryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryManifest_SiteId_ProjectId",
                table: "DeliveryManifest",
                columns: new[] { "SiteId", "ProjectId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeliveryManifest");
        }
    }
}
