using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class DropDeviceStandbyColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 还只写在设备标量列上的备路径，先收进 DeviceAcquisitionPath，再删列。
            migrationBuilder.Sql("""
                INSERT INTO DeviceAcquisitionPath (DeviceId, SortOrder, Enabled, GatewayId, ChannelId, Host, Port, SerialPort, BaudRate, DataBits, Parity, StopBits, TimeoutMs)
                SELECT Id, 1, 1, StandbyGatewayId, StandbyChannelId, StandbyHost, StandbyPort, StandbySerialPort, StandbyBaudRate, StandbyDataBits, StandbyParity, StandbyStopBits, StandbyTimeoutMs
                FROM Device
                WHERE NOT EXISTS (SELECT 1 FROM DeviceAcquisitionPath p WHERE p.DeviceId = Device.Id)
                  AND (StandbyGatewayId IS NOT NULL OR StandbyChannelId IS NOT NULL
                       OR (StandbyHost IS NOT NULL AND TRIM(StandbyHost) <> '') OR StandbyPort IS NOT NULL
                       OR (StandbySerialPort IS NOT NULL AND TRIM(StandbySerialPort) <> ''))
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Device_AcquisitionGateway_StandbyGatewayId",
                table: "Device");

            migrationBuilder.DropIndex(
                name: "IX_Device_StandbyChannelId",
                table: "Device");

            migrationBuilder.DropIndex(
                name: "IX_Device_StandbyGatewayId",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyBaudRate",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyChannelId",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyDataBits",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyGatewayId",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyHost",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyParity",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyPort",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbySerialPort",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyStopBits",
                table: "Device");

            migrationBuilder.DropColumn(
                name: "StandbyTimeoutMs",
                table: "Device");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "StandbyBaudRate",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyChannelId",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyDataBits",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyGatewayId",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StandbyHost",
                table: "Device",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyParity",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyPort",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StandbySerialPort",
                table: "Device",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyStopBits",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandbyTimeoutMs",
                table: "Device",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Device_StandbyChannelId",
                table: "Device",
                column: "StandbyChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_Device_StandbyGatewayId",
                table: "Device",
                column: "StandbyGatewayId");

            migrationBuilder.AddForeignKey(
                name: "FK_Device_AcquisitionGateway_StandbyGatewayId",
                table: "Device",
                column: "StandbyGatewayId",
                principalTable: "AcquisitionGateway",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
