using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddDeviceAcquisitionPathTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeviceAcquisitionPath",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: true),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: true),
                    Host = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Port = table.Column<int>(type: "INTEGER", nullable: true),
                    SerialPort = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    BaudRate = table.Column<int>(type: "INTEGER", nullable: true),
                    DataBits = table.Column<int>(type: "INTEGER", nullable: true),
                    Parity = table.Column<int>(type: "INTEGER", nullable: true),
                    StopBits = table.Column<int>(type: "INTEGER", nullable: true),
                    TimeoutMs = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceAcquisitionPath", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DeviceAcquisitionPath_AcquisitionGateway_GatewayId",
                        column: x => x.GatewayId,
                        principalTable: "AcquisitionGateway",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeviceAcquisitionPath_Device_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Device",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceAcquisitionPath_ChannelId",
                table: "DeviceAcquisitionPath",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceAcquisitionPath_DeviceId_SortOrder",
                table: "DeviceAcquisitionPath",
                columns: new[] { "DeviceId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceAcquisitionPath_GatewayId",
                table: "DeviceAcquisitionPath",
                column: "GatewayId");

            // 把已有的一主一备标量配置迁入有序列表，保留 Standby* 列以便兼容旧客户端。
            migrationBuilder.Sql("""
                INSERT INTO DeviceAcquisitionPath (DeviceId, SortOrder, Enabled, GatewayId, ChannelId, Host, Port, SerialPort, BaudRate, DataBits, Parity, StopBits, TimeoutMs)
                SELECT Id, 1, 1, StandbyGatewayId, StandbyChannelId, StandbyHost, StandbyPort, StandbySerialPort, StandbyBaudRate, StandbyDataBits, StandbyParity, StandbyStopBits, StandbyTimeoutMs
                FROM Device
                WHERE StandbyGatewayId IS NOT NULL OR StandbyChannelId IS NOT NULL OR (StandbyHost IS NOT NULL AND TRIM(StandbyHost) <> '') OR StandbyPort IS NOT NULL
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeviceAcquisitionPath");
        }
    }
}
