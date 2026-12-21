using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddProductionBatchSnapshotsAndReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GoodCount",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "KeyPointMappingJson",
                table: "ProductionBatches",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "KeyPointMappingVersion",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "PendingInspectionCount",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ProductName",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "QuantityNote",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "QuantityReconciled",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "QuantityReconciledBy",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "QuantityReconciledTs",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecipeEffective",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "RecipeEffectiveTs",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecipeSnapshotJson",
                table: "ProductionBatches",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "RecipeTemplateId",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "RecipeTemplateRevision",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "ReviewKind",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ReviewNote",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReviewResolved",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReviewResult",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewedBy",
                table: "ProductionBatches",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ReviewedTs",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReworkCount",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ScrapCount",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "SequenceRevision",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SequenceSnapshotJson",
                table: "ProductionBatches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SequenceStartedTs",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitRevision",
                table: "ProductionBatches",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "UnitSnapshotJson",
                table: "ProductionBatches",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "GatewayBatchTraces",
                columns: table => new
                {
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    StreamId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    PayloadBytes = table.Column<int>(type: "INTEGER", nullable: false),
                    SubmittedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ReceivedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    HistoryCompletedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    DeadLetteredTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Failure = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayBatchTraces", x => new { x.GatewayId, x.StreamId, x.Sequence });
                });

            migrationBuilder.CreateTable(
                name: "GatewayStorageReports",
                columns: table => new
                {
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReportJson = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayStorageReports", x => x.GatewayId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayBatchTraces_GatewayId_ReceivedTs",
                table: "GatewayBatchTraces",
                columns: new[] { "GatewayId", "ReceivedTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GatewayBatchTraces");

            migrationBuilder.DropTable(
                name: "GatewayStorageReports");

            migrationBuilder.DropColumn(
                name: "GoodCount",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "KeyPointMappingJson",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "KeyPointMappingVersion",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "PendingInspectionCount",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ProductName",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "QuantityNote",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "QuantityReconciled",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "QuantityReconciledBy",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "QuantityReconciledTs",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "RecipeEffective",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "RecipeEffectiveTs",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "RecipeSnapshotJson",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "RecipeTemplateId",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "RecipeTemplateRevision",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReviewKind",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReviewNote",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReviewResolved",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReviewResult",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReviewedTs",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ReworkCount",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "ScrapCount",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "SequenceRevision",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "SequenceSnapshotJson",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "SequenceStartedTs",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "UnitRevision",
                table: "ProductionBatches");

            migrationBuilder.DropColumn(
                name: "UnitSnapshotJson",
                table: "ProductionBatches");
        }
    }
}
