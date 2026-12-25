using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddPersistentAuthSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuthAccessSessions",
                columns: table => new
                {
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FamilyId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthAccessSessions", x => x.SessionId);
                });

            migrationBuilder.CreateTable(
                name: "AuthRealtimeConnections",
                columns: table => new
                {
                    ConnectionId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    NodeId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    CredentialsVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    AccessSignature = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false, defaultValue: ""),
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LastHeartbeatTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthRealtimeConnections", x => x.ConnectionId);
                });

            migrationBuilder.CreateTable(
                name: "AuthRefreshSessions",
                columns: table => new
                {
                    TokenHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    FamilyId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AccessSessionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    CsrfToken = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    CredentialsVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SharedWorkstation = table.Column<bool>(type: "INTEGER", nullable: false),
                    IssuedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    RotatedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthRefreshSessions", x => x.TokenHash);
                });

            migrationBuilder.CreateTable(
                name: "AuthRevokedSessions",
                columns: table => new
                {
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthRevokedSessions", x => x.SessionId);
                });

            migrationBuilder.CreateTable(
                name: "AuthSessionRevocationEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    NodeId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Target = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthSessionRevocationEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuthAccessSessions_ExpiresTs",
                table: "AuthAccessSessions",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_AuthAccessSessions_FamilyId",
                table: "AuthAccessSessions",
                column: "FamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRealtimeConnections_LastHeartbeatTs",
                table: "AuthRealtimeConnections",
                column: "LastHeartbeatTs");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRealtimeConnections_NodeId",
                table: "AuthRealtimeConnections",
                column: "NodeId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRealtimeConnections_SessionId",
                table: "AuthRealtimeConnections",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRealtimeConnections_UserId",
                table: "AuthRealtimeConnections",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRefreshSessions_ExpiresTs",
                table: "AuthRefreshSessions",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRefreshSessions_FamilyId",
                table: "AuthRefreshSessions",
                column: "FamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRefreshSessions_UserId",
                table: "AuthRefreshSessions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AuthRevokedSessions_ExpiresTs",
                table: "AuthRevokedSessions",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_AuthSessionRevocationEvents_CreatedTs",
                table: "AuthSessionRevocationEvents",
                column: "CreatedTs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuthAccessSessions");

            migrationBuilder.DropTable(
                name: "AuthRealtimeConnections");

            migrationBuilder.DropTable(
                name: "AuthRefreshSessions");

            migrationBuilder.DropTable(
                name: "AuthRevokedSessions");

            migrationBuilder.DropTable(
                name: "AuthSessionRevocationEvents");
        }
    }
}
