using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddHmiLibraryVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LatestVersion",
                table: "HmiLibraryItem",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PublishedVersion",
                table: "HmiLibraryItem",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "HmiLibraryVersion",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Svg = table.Column<string>(type: "TEXT", nullable: true),
                    DocumentJson = table.Column<string>(type: "TEXT", nullable: true),
                    PlaceholdersJson = table.Column<string>(type: "TEXT", nullable: false),
                    Width = table.Column<double>(type: "REAL", nullable: false),
                    Height = table.Column<double>(type: "REAL", nullable: false),
                    Checksum = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ChangeNote = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HmiLibraryVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HmiLibraryVersion_HmiLibraryItem_ItemId",
                        column: x => x.ItemId,
                        principalTable: "HmiLibraryItem",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HmiLibraryVersion_ItemId_Version",
                table: "HmiLibraryVersion",
                columns: new[] { "ItemId", "Version" },
                unique: true);

            // 已有图库项视为已发布的 v1，保证升级后草稿和旧画面行为不变。
            migrationBuilder.Sql("""
                INSERT INTO HmiLibraryVersion
                    (ItemId, Version, Name, Category, Kind, Svg, DocumentJson, PlaceholdersJson,
                     Width, Height, Checksum, ChangeNote, CreatedTs, CreatedBy, PublishedTs, PublishedBy)
                SELECT Id, 1, Name, Category, Kind, Svg, DocumentJson, PlaceholdersJson,
                       Width, Height, 'legacy', '迁移生成', UpdatedTs, UpdatedBy, UpdatedTs, UpdatedBy
                FROM HmiLibraryItem WHERE PublishedVersion = 0;
                UPDATE HmiLibraryItem SET LatestVersion = 1, PublishedVersion = 1 WHERE PublishedVersion = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HmiLibraryVersion");

            migrationBuilder.DropColumn(
                name: "LatestVersion",
                table: "HmiLibraryItem");

            migrationBuilder.DropColumn(
                name: "PublishedVersion",
                table: "HmiLibraryItem");
        }
    }
}
