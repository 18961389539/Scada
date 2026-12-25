using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddAuthorizationModelVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuthorizationModelChangeEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    ChangedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ChangedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ChangeType = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SourceNodeId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthorizationModelChangeEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuthorizationModelVersion",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    ChangedAt = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    ChangedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "system"),
                    ChangeType = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: "init")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthorizationModelVersion", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizationModelChangeEvent_ChangedAt",
                table: "AuthorizationModelChangeEvent",
                column: "ChangedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AuthorizationModelChangeEvent_Version",
                table: "AuthorizationModelChangeEvent",
                column: "Version",
                unique: true);

            // 单行版本记录：后续所有授权相关写入由数据库触发器在同一事务内递增，
            // 包括 EF SaveChanges、ExecuteDelete、工程包导入与裸 SQL，任一路径都不会漏记版本。
            migrationBuilder.Sql(
                "INSERT INTO \"AuthorizationModelVersion\" (\"Id\", \"Version\", \"ChangedAt\", \"ChangedBy\", \"ChangeType\") " +
                "VALUES (1, 1, 0, 'system', 'init');");

            foreach (var table in WatchedTables)
            {
                foreach (var operation in new[] { "Insert", "Update", "Delete" })
                {
                    var keyword = operation.ToUpperInvariant();
                    migrationBuilder.Sql(
                        $"CREATE TRIGGER \"AuthVersion_{table}_{operation}\" " +
                        $"AFTER {keyword} ON \"{table}\" " +
                        "BEGIN " +
                        "UPDATE \"AuthorizationModelVersion\" " +
                        "SET \"Version\" = \"Version\" + 1, " +
                        "\"ChangedAt\" = CAST(strftime('%s', 'now') AS INTEGER) * 1000, " +
                        "\"ChangedBy\" = 'db-trigger', " +
                        $"\"ChangeType\" = '{table}:{operation}' " +
                        "WHERE \"Id\" = 1; " +
                        "END;");
                }
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in WatchedTables)
            {
                foreach (var operation in new[] { "Insert", "Update", "Delete" })
                    migrationBuilder.Sql($"DROP TRIGGER IF EXISTS \"AuthVersion_{table}_{operation}\";");
            }
            migrationBuilder.DropTable(
                name: "AuthorizationModelChangeEvent");

            migrationBuilder.DropTable(
                name: "AuthorizationModelVersion");
        }

        // 授权模型覆盖的全部配置表：用户、角色、分配、区域、设备、测点、测点依赖。
        private static readonly string[] WatchedTables =
        [
            "User", "AccessRole", "UserRoleAssignment", "Area", "Device", "Tag", "TagDependency"
        ];
    }
}
