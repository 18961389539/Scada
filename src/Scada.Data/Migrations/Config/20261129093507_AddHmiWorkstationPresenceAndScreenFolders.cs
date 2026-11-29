using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddHmiWorkstationPresenceAndScreenFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FolderId",
                table: "ProcessScreen",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastSeenTs",
                table: "HmiWorkstation",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "MonitorMapJson",
                table: "HmiWorkstation",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProcessScreenFolder",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    ParentId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessScreenFolder", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessScreenFolder_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProcessScreenFolder_ProcessScreenFolder_ParentId",
                        column: x => x.ParentId,
                        principalTable: "ProcessScreenFolder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessScreen_FolderId",
                table: "ProcessScreen",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessScreenFolder_AreaId_ParentId_Name",
                table: "ProcessScreenFolder",
                columns: new[] { "AreaId", "ParentId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessScreenFolder_ParentId",
                table: "ProcessScreenFolder",
                column: "ParentId");

            migrationBuilder.AddForeignKey(
                name: "FK_ProcessScreen_ProcessScreenFolder_FolderId",
                table: "ProcessScreen",
                column: "FolderId",
                principalTable: "ProcessScreenFolder",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProcessScreen_ProcessScreenFolder_FolderId",
                table: "ProcessScreen");

            migrationBuilder.DropTable(
                name: "ProcessScreenFolder");

            migrationBuilder.DropIndex(
                name: "IX_ProcessScreen_FolderId",
                table: "ProcessScreen");

            migrationBuilder.DropColumn(
                name: "FolderId",
                table: "ProcessScreen");

            migrationBuilder.DropColumn(
                name: "LastSeenTs",
                table: "HmiWorkstation");

            migrationBuilder.DropColumn(
                name: "MonitorMapJson",
                table: "HmiWorkstation");
        }
    }
}
