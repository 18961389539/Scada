using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddConfigVersionReasonAndLineage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChangeReason",
                table: "ConfigVersions",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "PreviousVersionId",
                table: "ConfigVersions",
                type: "INTEGER",
                nullable: true);

            // 旧版本没有单独记录变更原因：把原说明回填为原因，历史版本在页面上不显示为空。
            migrationBuilder.Sql("UPDATE \"ConfigVersions\" SET \"ChangeReason\" = \"Note\" WHERE \"ChangeReason\" = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChangeReason",
                table: "ConfigVersions");

            migrationBuilder.DropColumn(
                name: "PreviousVersionId",
                table: "ConfigVersions");
        }
    }
}