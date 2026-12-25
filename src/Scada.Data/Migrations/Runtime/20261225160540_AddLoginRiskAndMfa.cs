using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddLoginRiskAndMfa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuthMfaTickets",
                columns: table => new
                {
                    TicketHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    ClientIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    IssuedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ConsumedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    FailedAttempts = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthMfaTickets", x => x.TicketHash);
                });

            migrationBuilder.CreateTable(
                name: "LoginRiskRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    AccountKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    ClientIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    DeviceFingerprint = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    FailureCount = table.Column<int>(type: "INTEGER", nullable: false),
                    FirstFailureTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastFailureTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LockedUntilTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastFailureReason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    LastUserAgent = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false, defaultValue: ""),
                    LockCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AlarmRaisedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LoginRiskRecords", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuthMfaTickets_ExpiresTs",
                table: "AuthMfaTickets",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_AuthMfaTickets_UserId",
                table: "AuthMfaTickets",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_LoginRiskRecords_LastFailureTs",
                table: "LoginRiskRecords",
                column: "LastFailureTs");

            migrationBuilder.CreateIndex(
                name: "IX_LoginRiskRecords_LockedUntilTs",
                table: "LoginRiskRecords",
                column: "LockedUntilTs");

            migrationBuilder.CreateIndex(
                name: "IX_LoginRiskRecords_Scope_AccountKey_ClientIp",
                table: "LoginRiskRecords",
                columns: new[] { "Scope", "AccountKey", "ClientIp" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuthMfaTickets");

            migrationBuilder.DropTable(
                name: "LoginRiskRecords");
        }
    }
}
