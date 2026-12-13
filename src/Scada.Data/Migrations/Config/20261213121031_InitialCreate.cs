using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccessRole",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Permissions = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccessRole", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AcquisitionGateway",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    TokenHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    InstanceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActiveStreamId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LeaseUntilTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastSeenTs = table.Column<long>(type: "INTEGER", nullable: false),
                    AgentVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    CapabilitiesJson = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false, defaultValue: "[]"),
                    AppliedRevision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    PendingBatches = table.Column<long>(type: "INTEGER", nullable: false),
                    PendingBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    OldestPendingTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcquisitionGateway", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmAnalyticsConfig",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    ThresholdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmAnalyticsConfig", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnnunciatorPanel",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    LatchMode = table.Column<int>(type: "INTEGER", nullable: false),
                    SilenceMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    FlashOnMs = table.Column<int>(type: "INTEGER", nullable: false),
                    FlashOffMs = table.Column<int>(type: "INTEGER", nullable: false),
                    CriticalFlashOnMs = table.Column<int>(type: "INTEGER", nullable: false),
                    CriticalFlashOffMs = table.Column<int>(type: "INTEGER", nullable: false),
                    BrowserSound = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnnunciatorPanel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Area",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Area", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditOutbox",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditOutbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Channel",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Protocol = table.Column<int>(type: "INTEGER", nullable: false),
                    Host = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false, defaultValue: "127.0.0.1"),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    SerialPort = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: "COM1"),
                    BaudRate = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 9600),
                    DataBits = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 8),
                    Parity = table.Column<int>(type: "INTEGER", nullable: false),
                    StopBits = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    TimeoutMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 3000),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Channel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ConfigVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PackageJson = table.Column<string>(type: "TEXT", nullable: false),
                    ContentSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DutyShift",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    StartMinute = table.Column<int>(type: "INTEGER", nullable: false),
                    EndMinute = table.Column<int>(type: "INTEGER", nullable: false),
                    Days = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DutyShift", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExternalApiKey",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    KeyPrefix = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    KeyHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Scopes = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaIdsJson = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    RateLimitPerMinute = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    LastUsedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalApiKey", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HmiLayout",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DocumentJson = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PublishedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PublishedJson = table.Column<string>(type: "TEXT", nullable: true),
                    PublishedRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HmiLayout", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HmiLibraryItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Svg = table.Column<string>(type: "TEXT", nullable: true),
                    DocumentJson = table.Column<string>(type: "TEXT", nullable: true),
                    PlaceholdersJson = table.Column<string>(type: "TEXT", nullable: false),
                    Width = table.Column<double>(type: "REAL", nullable: false),
                    Height = table.Column<double>(type: "REAL", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HmiLibraryItem", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KioskPlaylist",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ScreenIdsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    IntervalSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    MonitorOnly = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KioskPlaylist", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationChannel",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    SettingsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    SecretProtected = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationChannel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ObjectTemplate",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DraftJson = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    LatestVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectTemplate", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OeeConfig",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ThresholdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeConfig", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualityDefectCode",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Code = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityDefectCode", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScriptLibraries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    PublishedSource = table.Column<string>(type: "TEXT", nullable: false),
                    PublishedRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScriptLibraries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SerialProfile",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Port = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    BaudRate = table.Column<int>(type: "INTEGER", nullable: false),
                    DataBits = table.Column<int>(type: "INTEGER", nullable: false),
                    Parity = table.Column<int>(type: "INTEGER", nullable: false),
                    StopBits = table.Column<int>(type: "INTEGER", nullable: false),
                    Encoding = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    NewLine = table.Column<string>(type: "TEXT", maxLength: 4, nullable: false),
                    ReadTimeoutMs = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxReplyChars = table.Column<int>(type: "INTEGER", nullable: false),
                    DtrEnable = table.Column<bool>(type: "INTEGER", nullable: false),
                    RtsEnable = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SerialProfile", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SiteOperationsSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftTimeZone = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteOperationsSettings", x => x.Id);
                    table.CheckConstraint("CK_SiteOperationsSettings_Singleton", "Id = 1");
                });

            migrationBuilder.CreateTable(
                name: "SparePart",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Code = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Specification = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false, defaultValue: ""),
                    Stock = table.Column<double>(type: "REAL", nullable: false),
                    MinStock = table.Column<double>(type: "REAL", nullable: false),
                    Location = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    Supplier = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    UnitPrice = table.Column<double>(type: "REAL", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SparePart", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "User",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PasswordHash = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Role = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Locale = table.Column<string>(type: "TEXT", maxLength: 10, nullable: true),
                    MustChangePassword = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    PasswordChangedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_User", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GatewayConfiguration",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayConfiguration", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GatewayConfiguration_AcquisitionGateway_GatewayId",
                        column: x => x.GatewayId,
                        principalTable: "AcquisitionGateway",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AnnunciatorLevelMap",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PanelId = table.Column<int>(type: "INTEGER", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false),
                    Horn = table.Column<bool>(type: "INTEGER", nullable: false),
                    Beacon = table.Column<bool>(type: "INTEGER", nullable: false),
                    TowerRed = table.Column<bool>(type: "INTEGER", nullable: false),
                    TowerYellow = table.Column<bool>(type: "INTEGER", nullable: false),
                    TowerBlue = table.Column<bool>(type: "INTEGER", nullable: false),
                    TowerGreen = table.Column<bool>(type: "INTEGER", nullable: false),
                    Flash = table.Column<bool>(type: "INTEGER", nullable: false),
                    SoundKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnnunciatorLevelMap", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AnnunciatorLevelMap_AnnunciatorPanel_PanelId",
                        column: x => x.PanelId,
                        principalTable: "AnnunciatorPanel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CalcJobs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    IntervalMs = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    InputTagId = table.Column<int>(type: "INTEGER", nullable: true),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Factor = table.Column<double>(type: "REAL", nullable: false),
                    CounterMax = table.Column<double>(type: "REAL", nullable: true),
                    MaxDelta = table.Column<double>(type: "REAL", nullable: true),
                    BadQuality = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxGapSec = table.Column<int>(type: "INTEGER", nullable: false),
                    RunThreshold = table.Column<double>(type: "REAL", nullable: false),
                    MaintenanceHours = table.Column<double>(type: "REAL", nullable: true),
                    ResetPeriod = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftStarts = table.Column<string>(type: "TEXT", nullable: false),
                    TouJson = table.Column<string>(type: "TEXT", nullable: false),
                    Script = table.Column<string>(type: "TEXT", nullable: false),
                    ReadTags = table.Column<string>(type: "TEXT", nullable: false),
                    WriteTags = table.Column<string>(type: "TEXT", nullable: false),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    ChangeDeadband = table.Column<double>(type: "REAL", nullable: false, defaultValue: 0.0),
                    ChangeCooldownMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    AlarmMinLevel = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    AlarmOnRaise = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    AlarmOnAck = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    AlarmOnRecover = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    PublishedScript = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublishedReadTags = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublishedWriteTags = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublishedHistoryWindowSec = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    PublishedAlarmSnapshot = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    PublishedRevision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0),
                    PublishedTrigger = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    PublishedIntervalMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    PublishedChangeDeadband = table.Column<double>(type: "REAL", nullable: false, defaultValue: 0.0),
                    PublishedChangeCooldownMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    PublishedAlarmMinLevel = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    PublishedAlarmOnRaise = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    PublishedAlarmOnAck = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    PublishedAlarmOnRecover = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    HistoryWindowSec = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    AlarmSnapshot = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    Libraries = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublishedLibraries = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublishedLibrarySource = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    RunAsUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    RunAsUserName = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalcJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalcJobs_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DowntimeReason",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Code = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    Category = table.Column<int>(type: "INTEGER", nullable: false),
                    IsPlanned = table.Column<bool>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeReason", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DowntimeReason_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProcessScreenFolder",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    ParentId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L)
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

            migrationBuilder.CreateTable(
                name: "ProcessUnit",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    EquipmentModulesJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessUnit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessUnit_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductionProduct",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Code = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    IdealCycleSec = table.Column<double>(type: "REAL", nullable: false),
                    RatedUnitsPerHour = table.Column<double>(type: "REAL", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionProduct", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionProduct_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductionShift",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartMinute = table.Column<int>(type: "INTEGER", nullable: false),
                    EndMinute = table.Column<int>(type: "INTEGER", nullable: false),
                    Days = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionShift", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionShift_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportTemplates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Period = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftStarts = table.Column<string>(type: "TEXT", nullable: false),
                    ColumnsJson = table.Column<string>(type: "TEXT", nullable: false),
                    ScheduleEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ScheduleDelayMin = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduleSinceTs = table.Column<long>(type: "INTEGER", nullable: true),
                    EmailChannelId = table.Column<int>(type: "INTEGER", nullable: true),
                    EmailRecipients = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportTemplates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportTemplates_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Device",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Protocol = table.Column<int>(type: "INTEGER", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    StationNumber = table.Column<byte>(type: "INTEGER", nullable: false),
                    ByteOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    PollIntervalMs = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeoutMs = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: true),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    DisabledSinceTs = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0),
                    SerialPort = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: "COM1"),
                    BaudRate = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 9600),
                    DataBits = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 8),
                    Parity = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    StopBits = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    Cpu = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 3),
                    Rack = table.Column<short>(type: "INTEGER", nullable: false, defaultValue: 0),
                    Slot = table.Column<short>(type: "INTEGER", nullable: false, defaultValue: (short)1),
                    OpcEndpointUrl = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false, defaultValue: "opc.tcp://localhost:4840"),
                    OpcSecurityMode = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 2),
                    OpcSecurityPolicy = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    OpcUserName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    OpcPasswordProtected = table.Column<string>(type: "TEXT", nullable: true),
                    ProtocolOptions = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false, defaultValue: ""),
                    SimulationEnabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    SimulationOptions = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false, defaultValue: ""),
                    FailoverHoldMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 10000),
                    SwitchbackHoldMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 30000),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Device", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Device_AcquisitionGateway_GatewayId",
                        column: x => x.GatewayId,
                        principalTable: "AcquisitionGateway",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Device_Channel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HmiLayoutVersion",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LayoutId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DocumentJson = table.Column<string>(type: "TEXT", nullable: false),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    RestoredFromRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ScreenRevisionsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HmiLayoutVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HmiLayoutVersion_HmiLayout_LayoutId",
                        column: x => x.LayoutId,
                        principalTable: "HmiLayout",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "HmiWorkstation",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    LayoutId = table.Column<int>(type: "INTEGER", nullable: true),
                    AllowControl = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    MonitorMapJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    LastSeenTs = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0),
                    DisplaysJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HmiWorkstation", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HmiWorkstation_HmiLayout_LayoutId",
                        column: x => x.LayoutId,
                        principalTable: "HmiLayout",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "NotificationRoute",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    MinLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftId = table.Column<int>(type: "INTEGER", nullable: true),
                    Recipients = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    OnRaise = table.Column<bool>(type: "INTEGER", nullable: false),
                    OnRecover = table.Column<bool>(type: "INTEGER", nullable: false),
                    EscalateAfterMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    IncludeSimulated = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationRoute", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationRoute_DutyShift_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "DutyShift",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NotificationRoute_NotificationChannel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "NotificationChannel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ObjectTemplateVersion",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    DocumentJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectTemplateVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObjectTemplateVersion_ObjectTemplate_TemplateId",
                        column: x => x.TemplateId,
                        principalTable: "ObjectTemplate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SparePartMovement",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PartId = table.Column<int>(type: "INTEGER", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<double>(type: "REAL", nullable: false),
                    BalanceAfter = table.Column<double>(type: "REAL", nullable: false),
                    WorkOrderId = table.Column<int>(type: "INTEGER", nullable: true),
                    Operator = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SparePartMovement", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SparePartMovement_SparePart_PartId",
                        column: x => x.PartId,
                        principalTable: "SparePart",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UserRoleAssignment",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    RoleId = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserRoleAssignment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserRoleAssignment_AccessRole_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AccessRole",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserRoleAssignment_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserRoleAssignment_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CalcJobPublications",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Script = table.Column<string>(type: "TEXT", nullable: false),
                    ReadTags = table.Column<string>(type: "TEXT", nullable: false),
                    WriteTags = table.Column<string>(type: "TEXT", nullable: false),
                    HistoryWindowSec = table.Column<int>(type: "INTEGER", nullable: false),
                    AlarmSnapshot = table.Column<bool>(type: "INTEGER", nullable: false),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    IntervalMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    ChangeDeadband = table.Column<double>(type: "REAL", nullable: false, defaultValue: 0.0),
                    ChangeCooldownMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    AlarmMinLevel = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    AlarmOnRaise = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    AlarmOnAck = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    AlarmOnRecover = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    Libraries = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    LibrarySource = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalcJobPublications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalcJobPublications_CalcJobs_JobId",
                        column: x => x.JobId,
                        principalTable: "CalcJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProcessScreen",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    FolderId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DraftJson = table.Column<string>(type: "TEXT", nullable: false),
                    PublishedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PublishedJson = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    PublishedRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    DraftDirty = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessScreen", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessScreen_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProcessScreen_ProcessScreenFolder_FolderId",
                        column: x => x.FolderId,
                        principalTable: "ProcessScreenFolder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ControlSequences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitId = table.Column<int>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    DualApproval = table.Column<bool>(type: "INTEGER", nullable: false),
                    StepsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControlSequences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ControlSequences_ProcessUnit_UnitId",
                        column: x => x.UnitId,
                        principalTable: "ProcessUnit",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RecipeTemplates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitId = table.Column<int>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    DualApproval = table.Column<bool>(type: "INTEGER", nullable: false),
                    ParametersJson = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeTemplates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecipeTemplates_ProcessUnit_UnitId",
                        column: x => x.UnitId,
                        principalTable: "ProcessUnit",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Asset",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Code = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    Model = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    Manufacturer = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    SerialNumber = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    Location = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CommissionedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    WarrantyUntilTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Asset", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Asset_Device_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Device",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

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

            migrationBuilder.CreateTable(
                name: "Tag",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    Expression = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false, defaultValue: ""),
                    CalculationEnabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    CalculationIntervalMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1000),
                    InputMaxAgeMs = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 15000),
                    CalculationRevision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    JobId = table.Column<int>(type: "INTEGER", nullable: true),
                    JobOutput = table.Column<string>(type: "TEXT", nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Area = table.Column<int>(type: "INTEGER", nullable: false),
                    ScanRateMs = table.Column<int>(type: "INTEGER", nullable: true),
                    Address = table.Column<int>(type: "INTEGER", nullable: false),
                    DbNumber = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    BitOffset = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    NodeId = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false, defaultValue: ""),
                    DataType = table.Column<int>(type: "INTEGER", nullable: false),
                    TextLength = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    Scale = table.Column<double>(type: "REAL", nullable: false, defaultValue: 1.0),
                    Offset = table.Column<double>(type: "REAL", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    Writable = table.Column<bool>(type: "INTEGER", nullable: false),
                    ArchiveMode = table.Column<int>(type: "INTEGER", nullable: false),
                    Deadband = table.Column<double>(type: "REAL", nullable: false),
                    ArchivePeriodSec = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 600),
                    MinValue = table.Column<double>(type: "REAL", nullable: true),
                    MaxValue = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tag", x => x.Id);
                    table.CheckConstraint("CK_Tag_Source", "(Kind = 0 AND DeviceId IS NOT NULL) OR (Kind = 1 AND DeviceId IS NULL AND Writable = 0) OR (Kind = 2 AND DeviceId IS NULL AND Writable = 0 AND JobId IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_Tag_Device_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Device",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ObjectInstance",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    AppliedVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    BaseAddress = table.Column<int>(type: "INTEGER", nullable: false),
                    StartAddress = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false, defaultValue: ""),
                    ScreenId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineJson = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectInstance", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObjectInstance_Device_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Device",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ObjectInstance_ObjectTemplate_TemplateId",
                        column: x => x.TemplateId,
                        principalTable: "ObjectTemplate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ObjectInstance_ProcessScreen_ScreenId",
                        column: x => x.ScreenId,
                        principalTable: "ProcessScreen",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProcessScreenVersion",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ScreenId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DocumentJson = table.Column<string>(type: "TEXT", nullable: false),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    RestoredFromRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessScreenVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessScreenVersion_ProcessScreen_ScreenId",
                        column: x => x.ScreenId,
                        principalTable: "ProcessScreen",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Recipes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CurrentVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recipes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Recipes_RecipeTemplates_TemplateId",
                        column: x => x.TemplateId,
                        principalTable: "RecipeTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MaintenanceWorkOrder",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    AssetId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    Priority = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false, defaultValue: ""),
                    Assignee = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Reporter = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    PlannedStartTs = table.Column<long>(type: "INTEGER", nullable: true),
                    PlannedEndTs = table.Column<long>(type: "INTEGER", nullable: true),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    DowntimeMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    Resolution = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceWorkOrder", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaintenanceWorkOrder_Asset_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Asset",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MaintenanceWorkOrder_Device_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Device",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "AlarmRule",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    ActiveWhen = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    Threshold = table.Column<double>(type: "REAL", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false),
                    Category = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    Consequence = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    ResponseTimeSec = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 600),
                    AutoPriority = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    DelaySec = table.Column<int>(type: "INTEGER", nullable: false),
                    RecoverDeadband = table.Column<double>(type: "REAL", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    MessageEn = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CauseEn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ActionEn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Cause = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Action = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    BitIndex = table.Column<int>(type: "INTEGER", nullable: true),
                    Expression = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    OffDelaySec = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    SuppressTagId = table.Column<int>(type: "INTEGER", nullable: true),
                    SuppressMode = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    OutOfService = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    OutOfServiceReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmRule", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlarmRule_Tag_TagId",
                        column: x => x.TagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AnnunciatorOutput",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PanelId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    ActiveValue = table.Column<double>(type: "REAL", nullable: false),
                    InactiveValue = table.Column<double>(type: "REAL", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnnunciatorOutput", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AnnunciatorOutput_AnnunciatorPanel_PanelId",
                        column: x => x.PanelId,
                        principalTable: "AnnunciatorPanel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AnnunciatorOutput_Tag_TagId",
                        column: x => x.TagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ControlPoints",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    RequireConfirm = table.Column<bool>(type: "INTEGER", nullable: false),
                    DualApproval = table.Column<bool>(type: "INTEGER", nullable: false),
                    ApprovalTimeoutSec = table.Column<int>(type: "INTEGER", nullable: false),
                    PermitExpression = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    PermitMessage = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    LimitMin = table.Column<double>(type: "REAL", nullable: true),
                    LimitMax = table.Column<double>(type: "REAL", nullable: true),
                    MaxStep = table.Column<double>(type: "REAL", nullable: true),
                    FeedbackExpression = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    FeedbackTimeoutMs = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControlPoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ControlPoints_Tag_TagId",
                        column: x => x.TagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductionLine",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    StateTagId = table.Column<int>(type: "INTEGER", nullable: true),
                    StateMapJson = table.Column<string>(type: "TEXT", nullable: false),
                    GoodCountTagId = table.Column<int>(type: "INTEGER", nullable: true),
                    RejectCountTagId = table.Column<int>(type: "INTEGER", nullable: true),
                    TotalCountTagId = table.Column<int>(type: "INTEGER", nullable: true),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    IdealCycleSec = table.Column<double>(type: "REAL", nullable: false),
                    RatedUnitsPerHour = table.Column<double>(type: "REAL", nullable: true),
                    TargetUnitsPerHour = table.Column<double>(type: "REAL", nullable: true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionLine", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionLine_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionLine_ProductionProduct_ProductId",
                        column: x => x.ProductId,
                        principalTable: "ProductionProduct",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ProductionLine_Tag_GoodCountTagId",
                        column: x => x.GoodCountTagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ProductionLine_Tag_RejectCountTagId",
                        column: x => x.RejectCountTagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ProductionLine_Tag_StateTagId",
                        column: x => x.StateTagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ProductionLine_Tag_TotalCountTagId",
                        column: x => x.TotalCountTagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "SpcChart",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    ChartType = table.Column<int>(type: "INTEGER", nullable: false),
                    SubgroupSize = table.Column<int>(type: "INTEGER", nullable: false),
                    SamplingIntervalSec = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineSubgroups = table.Column<int>(type: "INTEGER", nullable: false),
                    AutoLimits = table.Column<bool>(type: "INTEGER", nullable: false),
                    CenterLine = table.Column<double>(type: "REAL", nullable: true),
                    UpperControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    LowerControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    RangeCenter = table.Column<double>(type: "REAL", nullable: true),
                    RangeUpperControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    RangeLowerControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    LimitsEstablishedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    SpecUpperLimit = table.Column<double>(type: "REAL", nullable: true),
                    SpecLowerLimit = table.Column<double>(type: "REAL", nullable: true),
                    RuleBeyond3Sigma = table.Column<bool>(type: "INTEGER", nullable: false),
                    RuleTwoOfThreeBeyond2Sigma = table.Column<bool>(type: "INTEGER", nullable: false),
                    RuleFourOfFiveBeyond1Sigma = table.Column<bool>(type: "INTEGER", nullable: false),
                    RuleEightOnOneSide = table.Column<bool>(type: "INTEGER", nullable: false),
                    RuleRangeBeyondLimit = table.Column<bool>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    ConfigVersion = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcChart", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SpcChart_Tag_TagId",
                        column: x => x.TagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TagDependency",
                columns: table => new
                {
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    InputTagId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TagDependency", x => new { x.TagId, x.InputTagId });
                    table.ForeignKey(
                        name: "FK_TagDependency_Tag_InputTagId",
                        column: x => x.InputTagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TagDependency_Tag_TagId",
                        column: x => x.TagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TraceabilityJob",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    TriggerTagId = table.Column<int>(type: "INTEGER", nullable: false),
                    SnSource = table.Column<int>(type: "INTEGER", nullable: false),
                    SnFormat = table.Column<int>(type: "INTEGER", nullable: false),
                    SnTagIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    ScannerOptionsJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    FieldsJson = table.Column<string>(type: "TEXT", nullable: false),
                    ScanExpirySeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    DuplicateCheckEnabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    DuplicateCheckWindowDays = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 10),
                    AllowSimulated = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityJob", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TraceabilityJob_Tag_TriggerTagId",
                        column: x => x.TriggerTagId,
                        principalTable: "Tag",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RecipeVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RecipeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    ValuesJson = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecipeVersions_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AlarmShelve",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    User = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    StartTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UntilTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ClearedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ClearedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmShelve", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlarmShelve_AlarmRule_RuleId",
                        column: x => x.RuleId,
                        principalTable: "AlarmRule",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Area",
                columns: new[] { "Id", "Description", "Name", "Revision" },
                values: new object[] { 1, "升级前的设备与未指定区域的设备", "默认区域", 1L });

            migrationBuilder.CreateIndex(
                name: "IX_AccessRole_Name",
                table: "AccessRole",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AcquisitionGateway_Name",
                table: "AcquisitionGateway",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AlarmRule_TagId_Key",
                table: "AlarmRule",
                columns: new[] { "TagId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AlarmRule_TagId_Type",
                table: "AlarmRule",
                columns: new[] { "TagId", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmShelve_RuleId_ClearedTs",
                table: "AlarmShelve",
                columns: new[] { "RuleId", "ClearedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AnnunciatorLevelMap_PanelId_Level",
                table: "AnnunciatorLevelMap",
                columns: new[] { "PanelId", "Level" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnnunciatorOutput_PanelId_Kind",
                table: "AnnunciatorOutput",
                columns: new[] { "PanelId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnnunciatorOutput_TagId",
                table: "AnnunciatorOutput",
                column: "TagId");

            migrationBuilder.CreateIndex(
                name: "IX_AnnunciatorPanel_Name",
                table: "AnnunciatorPanel",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Area_Name",
                table: "Area",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Asset_AreaId",
                table: "Asset",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_Asset_Code",
                table: "Asset",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Asset_DeviceId",
                table: "Asset",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditOutbox_CreatedTs",
                table: "AuditOutbox",
                column: "CreatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_AuditOutbox_NextAttemptTs",
                table: "AuditOutbox",
                column: "NextAttemptTs");

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobPublications_JobId",
                table: "CalcJobPublications",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobs_AreaId",
                table: "CalcJobs",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobs_Name",
                table: "CalcJobs",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Channel_Name",
                table: "Channel",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConfigVersions_CreatedTs",
                table: "ConfigVersions",
                column: "CreatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_ControlPoints_TagId",
                table: "ControlPoints",
                column: "TagId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ControlSequences_Name",
                table: "ControlSequences",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ControlSequences_UnitId",
                table: "ControlSequences",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_Device_AreaId",
                table: "Device",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_Device_ChannelId",
                table: "Device",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_Device_GatewayId",
                table: "Device",
                column: "GatewayId");

            migrationBuilder.CreateIndex(
                name: "IX_Device_Name",
                table: "Device",
                column: "Name",
                unique: true);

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

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeReason_AreaId",
                table: "DowntimeReason",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeReason_Code",
                table: "DowntimeReason",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DutyShift_Name",
                table: "DutyShift",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalApiKey_KeyHash",
                table: "ExternalApiKey",
                column: "KeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalApiKey_Name",
                table: "ExternalApiKey",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayConfiguration_GatewayId_Revision",
                table: "GatewayConfiguration",
                columns: new[] { "GatewayId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HmiLayout_Name",
                table: "HmiLayout",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HmiLayoutVersion_LayoutId_Revision",
                table: "HmiLayoutVersion",
                columns: new[] { "LayoutId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HmiLibraryItem_Key",
                table: "HmiLibraryItem",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HmiWorkstation_LayoutId",
                table: "HmiWorkstation",
                column: "LayoutId");

            migrationBuilder.CreateIndex(
                name: "IX_HmiWorkstation_Name",
                table: "HmiWorkstation",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KioskPlaylist_Name",
                table: "KioskPlaylist",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_AreaId_Status",
                table: "MaintenanceWorkOrder",
                columns: new[] { "AreaId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_AssetId",
                table: "MaintenanceWorkOrder",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_DeviceId",
                table: "MaintenanceWorkOrder",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_Number",
                table: "MaintenanceWorkOrder",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_Status",
                table: "MaintenanceWorkOrder",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationChannel_Name",
                table: "NotificationChannel",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationRoute_AreaId",
                table: "NotificationRoute",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationRoute_ChannelId",
                table: "NotificationRoute",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationRoute_ShiftId",
                table: "NotificationRoute",
                column: "ShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectInstance_DeviceId_Name",
                table: "ObjectInstance",
                columns: new[] { "DeviceId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObjectInstance_ScreenId",
                table: "ObjectInstance",
                column: "ScreenId");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectInstance_TemplateId",
                table: "ObjectInstance",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectTemplate_Name",
                table: "ObjectTemplate",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObjectTemplateVersion_TemplateId_Version",
                table: "ObjectTemplateVersion",
                columns: new[] { "TemplateId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessScreen_AreaId",
                table: "ProcessScreen",
                column: "AreaId");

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

            migrationBuilder.CreateIndex(
                name: "IX_ProcessScreenVersion_ScreenId_Revision",
                table: "ProcessScreenVersion",
                columns: new[] { "ScreenId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessUnit_AreaId_Name",
                table: "ProcessUnit",
                columns: new[] { "AreaId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_AreaId",
                table: "ProductionLine",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_GoodCountTagId",
                table: "ProductionLine",
                column: "GoodCountTagId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_Name",
                table: "ProductionLine",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_ProductId",
                table: "ProductionLine",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_RejectCountTagId",
                table: "ProductionLine",
                column: "RejectCountTagId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_StateTagId",
                table: "ProductionLine",
                column: "StateTagId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLine_TotalCountTagId",
                table: "ProductionLine",
                column: "TotalCountTagId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionProduct_AreaId",
                table: "ProductionProduct",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionProduct_Name",
                table: "ProductionProduct",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductionShift_AreaId_Name",
                table: "ProductionShift",
                columns: new[] { "AreaId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityDefectCode_Code",
                table: "QualityDefectCode",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityDefectCode_Enabled",
                table: "QualityDefectCode",
                column: "Enabled");

            migrationBuilder.CreateIndex(
                name: "IX_Recipes_TemplateId_Name",
                table: "Recipes",
                columns: new[] { "TemplateId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecipeTemplates_Name",
                table: "RecipeTemplates",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecipeTemplates_UnitId",
                table: "RecipeTemplates",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_RecipeVersions_RecipeId_Version",
                table: "RecipeVersions",
                columns: new[] { "RecipeId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportTemplates_AreaId",
                table: "ReportTemplates",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportTemplates_Name",
                table: "ReportTemplates",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptLibraries_Name",
                table: "ScriptLibraries",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SerialProfile_Name",
                table: "SerialProfile",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SparePart_Code",
                table: "SparePart",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SparePart_Enabled",
                table: "SparePart",
                column: "Enabled");

            migrationBuilder.CreateIndex(
                name: "IX_SparePartMovement_PartId_Ts",
                table: "SparePartMovement",
                columns: new[] { "PartId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_SparePartMovement_WorkOrderId",
                table: "SparePartMovement",
                column: "WorkOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_SpcChart_AreaId",
                table: "SpcChart",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_SpcChart_TagId",
                table: "SpcChart",
                column: "TagId");

            migrationBuilder.CreateIndex(
                name: "IX_Tag_AreaId",
                table: "Tag",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_Tag_DeviceId_Name",
                table: "Tag",
                columns: new[] { "DeviceId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tag_JobId_JobOutput",
                table: "Tag",
                columns: new[] { "JobId", "JobOutput" });

            migrationBuilder.CreateIndex(
                name: "IX_Tag_Name",
                table: "Tag",
                column: "Name",
                unique: true,
                filter: "DeviceId IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TagDependency_InputTagId",
                table: "TagDependency",
                column: "InputTagId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityJob_TriggerTagId",
                table: "TraceabilityJob",
                column: "TriggerTagId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_User_UserName",
                table: "User",
                column: "UserName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserRoleAssignment_AreaId",
                table: "UserRoleAssignment",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_UserRoleAssignment_RoleId",
                table: "UserRoleAssignment",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_UserRoleAssignment_UserId_RoleId_AreaId",
                table: "UserRoleAssignment",
                columns: new[] { "UserId", "RoleId", "AreaId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlarmAnalyticsConfig");

            migrationBuilder.DropTable(
                name: "AlarmShelve");

            migrationBuilder.DropTable(
                name: "AnnunciatorLevelMap");

            migrationBuilder.DropTable(
                name: "AnnunciatorOutput");

            migrationBuilder.DropTable(
                name: "AuditOutbox");

            migrationBuilder.DropTable(
                name: "CalcJobPublications");

            migrationBuilder.DropTable(
                name: "ConfigVersions");

            migrationBuilder.DropTable(
                name: "ControlPoints");

            migrationBuilder.DropTable(
                name: "ControlSequences");

            migrationBuilder.DropTable(
                name: "DeviceAcquisitionPath");

            migrationBuilder.DropTable(
                name: "DowntimeReason");

            migrationBuilder.DropTable(
                name: "ExternalApiKey");

            migrationBuilder.DropTable(
                name: "GatewayConfiguration");

            migrationBuilder.DropTable(
                name: "HmiLayoutVersion");

            migrationBuilder.DropTable(
                name: "HmiLibraryItem");

            migrationBuilder.DropTable(
                name: "HmiWorkstation");

            migrationBuilder.DropTable(
                name: "KioskPlaylist");

            migrationBuilder.DropTable(
                name: "MaintenanceWorkOrder");

            migrationBuilder.DropTable(
                name: "NotificationRoute");

            migrationBuilder.DropTable(
                name: "ObjectInstance");

            migrationBuilder.DropTable(
                name: "ObjectTemplateVersion");

            migrationBuilder.DropTable(
                name: "OeeConfig");

            migrationBuilder.DropTable(
                name: "ProcessScreenVersion");

            migrationBuilder.DropTable(
                name: "ProductionLine");

            migrationBuilder.DropTable(
                name: "ProductionShift");

            migrationBuilder.DropTable(
                name: "QualityDefectCode");

            migrationBuilder.DropTable(
                name: "RecipeVersions");

            migrationBuilder.DropTable(
                name: "ReportTemplates");

            migrationBuilder.DropTable(
                name: "ScriptLibraries");

            migrationBuilder.DropTable(
                name: "SerialProfile");

            migrationBuilder.DropTable(
                name: "SiteOperationsSettings");

            migrationBuilder.DropTable(
                name: "SparePartMovement");

            migrationBuilder.DropTable(
                name: "SpcChart");

            migrationBuilder.DropTable(
                name: "TagDependency");

            migrationBuilder.DropTable(
                name: "TraceabilityJob");

            migrationBuilder.DropTable(
                name: "UserRoleAssignment");

            migrationBuilder.DropTable(
                name: "AlarmRule");

            migrationBuilder.DropTable(
                name: "AnnunciatorPanel");

            migrationBuilder.DropTable(
                name: "CalcJobs");

            migrationBuilder.DropTable(
                name: "HmiLayout");

            migrationBuilder.DropTable(
                name: "Asset");

            migrationBuilder.DropTable(
                name: "DutyShift");

            migrationBuilder.DropTable(
                name: "NotificationChannel");

            migrationBuilder.DropTable(
                name: "ObjectTemplate");

            migrationBuilder.DropTable(
                name: "ProcessScreen");

            migrationBuilder.DropTable(
                name: "ProductionProduct");

            migrationBuilder.DropTable(
                name: "Recipes");

            migrationBuilder.DropTable(
                name: "SparePart");

            migrationBuilder.DropTable(
                name: "AccessRole");

            migrationBuilder.DropTable(
                name: "User");

            migrationBuilder.DropTable(
                name: "Tag");

            migrationBuilder.DropTable(
                name: "ProcessScreenFolder");

            migrationBuilder.DropTable(
                name: "RecipeTemplates");

            migrationBuilder.DropTable(
                name: "Device");

            migrationBuilder.DropTable(
                name: "ProcessUnit");

            migrationBuilder.DropTable(
                name: "AcquisitionGateway");

            migrationBuilder.DropTable(
                name: "Channel");

            migrationBuilder.DropTable(
                name: "Area");
        }
    }
}
