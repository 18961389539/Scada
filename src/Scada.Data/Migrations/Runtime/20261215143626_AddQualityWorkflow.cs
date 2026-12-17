using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddQualityWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MatchSource",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ProcessUnitId",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProductId",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecheckOfId",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SnBindingId",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandardId",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandardVersion",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "QualityInspection",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "QualityDisposition",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InspectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Round = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Method = table.Column<int>(type: "INTEGER", nullable: false),
                    Owner = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Basis = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    OpenedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    OpenedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    DueTs = table.Column<long>(type: "INTEGER", nullable: true),
                    DecidedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    DecidedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    ClosedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ClosedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CloseNote = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    RecheckInspectionId = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityDisposition", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualityDispositionEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DispositionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    User = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    FromStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    ToStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    Basis = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityDispositionEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualityInspectionItem",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InspectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    StandardItemId = table.Column<int>(type: "INTEGER", nullable: true),
                    Seq = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: ""),
                    Nominal = table.Column<double>(type: "REAL", nullable: true),
                    LowerTolerance = table.Column<double>(type: "REAL", nullable: true),
                    UpperTolerance = table.Column<double>(type: "REAL", nullable: true),
                    MeasuredValue = table.Column<double>(type: "REAL", nullable: true),
                    Passed = table.Column<bool>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityInspectionItem", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualitySnBinding",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    BatchNo = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Product = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    ProcessUnitId = table.Column<int>(type: "INTEGER", nullable: true),
                    Active = table.Column<bool>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: "Manual"),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualitySnBinding", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_ProcessUnitId",
                table: "QualityInspection",
                column: "ProcessUnitId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_ProductId",
                table: "QualityInspection",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_RecheckOfId",
                table: "QualityInspection",
                column: "RecheckOfId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_StandardId",
                table: "QualityInspection",
                column: "StandardId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityDisposition_InspectionId_Round",
                table: "QualityDisposition",
                columns: new[] { "InspectionId", "Round" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityDisposition_Owner",
                table: "QualityDisposition",
                column: "Owner");

            migrationBuilder.CreateIndex(
                name: "IX_QualityDisposition_Status",
                table: "QualityDisposition",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_QualityDispositionEvent_DispositionId_Ts",
                table: "QualityDispositionEvent",
                columns: new[] { "DispositionId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspectionItem_InspectionId_Seq",
                table: "QualityInspectionItem",
                columns: new[] { "InspectionId", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_QualitySnBinding_AreaId",
                table: "QualitySnBinding",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_QualitySnBinding_BatchNo",
                table: "QualitySnBinding",
                column: "BatchNo");

            migrationBuilder.CreateIndex(
                name: "IX_QualitySnBinding_Sn",
                table: "QualitySnBinding",
                column: "Sn",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QualityDisposition");

            migrationBuilder.DropTable(
                name: "QualityDispositionEvent");

            migrationBuilder.DropTable(
                name: "QualityInspectionItem");

            migrationBuilder.DropTable(
                name: "QualitySnBinding");

            migrationBuilder.DropIndex(
                name: "IX_QualityInspection_ProcessUnitId",
                table: "QualityInspection");

            migrationBuilder.DropIndex(
                name: "IX_QualityInspection_ProductId",
                table: "QualityInspection");

            migrationBuilder.DropIndex(
                name: "IX_QualityInspection_RecheckOfId",
                table: "QualityInspection");

            migrationBuilder.DropIndex(
                name: "IX_QualityInspection_StandardId",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "MatchSource",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "ProcessUnitId",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "ProductId",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "RecheckOfId",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "SnBindingId",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "StandardId",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "StandardVersion",
                table: "QualityInspection");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "QualityInspection");
        }
    }
}
