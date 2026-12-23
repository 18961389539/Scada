using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddDeliveryManualAndAcceptanceCases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcceptanceCaseEvidence",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: true),
                    Simulated = table.Column<bool>(type: "INTEGER", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    SourceRecordId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RecordedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RecordedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptanceCaseEvidence", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AcceptanceCaseRecord",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    CaseKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Expected = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Actual = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Executor = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ExecutedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    WriteTestId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptanceCaseRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AcceptanceCaseRun",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Phase = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    Environment = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Locked = table.Column<bool>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ProductVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PlanSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AcceptanceReportId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    ScanFileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ScanContentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ScanSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ScanContent = table.Column<byte[]>(type: "BLOB", nullable: true),
                    ScanUploadedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ScanUploadedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    SignedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    SignatureHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LockedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptanceCaseRun", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AcceptanceFinding",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    CaseId = table.Column<int>(type: "INTEGER", nullable: true),
                    Severity = table.Column<string>(type: "TEXT", maxLength: 4, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Owner = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ClosedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ClosedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ResolutionNote = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptanceFinding", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AcceptanceRetest",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    FindingId = table.Column<int>(type: "INTEGER", nullable: false),
                    AttemptNo = table.Column<int>(type: "INTEGER", nullable: false),
                    Result = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    RetestedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RetestedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptanceRetest", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AcceptanceSignoff",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    SignerRole = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    SignerName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SignerIdentity = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SignatureNote = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    SignatureSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RecordedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SignedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptanceSignoff", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProjectManual",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Role = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ConfigContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AutoSectionsJson = table.Column<string>(type: "TEXT", nullable: false),
                    HumanEditsJson = table.Column<string>(type: "TEXT", nullable: false),
                    ConflictsJson = table.Column<string>(type: "TEXT", nullable: false),
                    ScreenshotsJson = table.Column<string>(type: "TEXT", nullable: false),
                    SourceHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectManual", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceCaseEvidence_CaseId",
                table: "AcceptanceCaseEvidence",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceCaseEvidence_RunId",
                table: "AcceptanceCaseEvidence",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceCaseRecord_RunId_CaseKey",
                table: "AcceptanceCaseRecord",
                columns: new[] { "RunId", "CaseKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceCaseRun_CreatedTs",
                table: "AcceptanceCaseRun",
                column: "CreatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceCaseRun_Phase",
                table: "AcceptanceCaseRun",
                column: "Phase");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceCaseRun_Status",
                table: "AcceptanceCaseRun",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceFinding_RunId",
                table: "AcceptanceFinding",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceFinding_Status",
                table: "AcceptanceFinding",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceRetest_FindingId",
                table: "AcceptanceRetest",
                column: "FindingId");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceRetest_RunId",
                table: "AcceptanceRetest",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptanceSignoff_RunId_SignerRole",
                table: "AcceptanceSignoff",
                columns: new[] { "RunId", "SignerRole" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectManual_Role",
                table: "ProjectManual",
                column: "Role",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AcceptanceCaseEvidence");

            migrationBuilder.DropTable(
                name: "AcceptanceCaseRecord");

            migrationBuilder.DropTable(
                name: "AcceptanceCaseRun");

            migrationBuilder.DropTable(
                name: "AcceptanceFinding");

            migrationBuilder.DropTable(
                name: "AcceptanceRetest");

            migrationBuilder.DropTable(
                name: "AcceptanceSignoff");

            migrationBuilder.DropTable(
                name: "ProjectManual");
        }
    }
}
