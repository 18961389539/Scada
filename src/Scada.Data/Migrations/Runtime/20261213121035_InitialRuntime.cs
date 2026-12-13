using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class InitialRuntime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AlarmEvent",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: true),
                    EndReason = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: true),
                    Level = table.Column<int>(type: "INTEGER", nullable: false),
                    Category = table.Column<int>(type: "INTEGER", nullable: false),
                    Consequence = table.Column<int>(type: "INTEGER", nullable: false),
                    ResponseTimeSec = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false),
                    StartTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndTs = table.Column<long>(type: "INTEGER", nullable: true),
                    AckUser = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    AckTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    MessageEn = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Shelved = table.Column<bool>(type: "INTEGER", nullable: false),
                    Suppressed = table.Column<bool>(type: "INTEGER", nullable: false),
                    SuppressReason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Chattering = table.Column<bool>(type: "INTEGER", nullable: false),
                    FirstOut = table.Column<bool>(type: "INTEGER", nullable: false),
                    FirstUp = table.Column<bool>(type: "INTEGER", nullable: false),
                    Simulated = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmRollup",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Granularity = table.Column<int>(type: "INTEGER", nullable: false),
                    BucketTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false),
                    Category = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: true),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: true),
                    Message = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false),
                    Annunciated = table.Column<int>(type: "INTEGER", nullable: false),
                    Shelved = table.Column<int>(type: "INTEGER", nullable: false),
                    Suppressed = table.Column<int>(type: "INTEGER", nullable: false),
                    Chattering = table.Column<int>(type: "INTEGER", nullable: false),
                    Fleeting = table.Column<int>(type: "INTEGER", nullable: false),
                    AckCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AckSumMs = table.Column<long>(type: "INTEGER", nullable: false),
                    ClearCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ClearSumMs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmRollup", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmRollupState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    WatermarkTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastRunTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RebuildFromTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmRollupState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AnnunciatorSilence",
                columns: table => new
                {
                    PanelId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UntilTs = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ByUser = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnnunciatorSilence", x => x.PanelId);
                });

            migrationBuilder.CreateTable(
                name: "CalcJobSnapshots",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    PeriodKey = table.Column<string>(type: "TEXT", nullable: false),
                    PeriodStartTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    ValuesJson = table.Column<string>(type: "TEXT", nullable: false),
                    IncludesSimulation = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalcJobSnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CalcJobStates",
                columns: table => new
                {
                    JobId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    StateJson = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalcJobStates", x => x.JobId);
                });

            migrationBuilder.CreateTable(
                name: "ControlLockouts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    PlacedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlacedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PlacedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    RemovedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RemovedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RemoveReason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControlLockouts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ControlRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    Value = table.Column<double>(type: "REAL", nullable: true),
                    Text = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    SequenceId = table.Column<int>(type: "INTEGER", nullable: true),
                    RecipeDownloadId = table.Column<int>(type: "INTEGER", nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    RequestedByUserId = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RequestedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    DecidedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    DecidedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    DecidedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Comment = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ResultMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    RunId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControlRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ControlSequenceRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SequenceId = table.Column<int>(type: "INTEGER", nullable: false),
                    SequenceName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    StartedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    StartedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ApprovedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    StepsJson = table.Column<string>(type: "TEXT", nullable: false),
                    DefinitionJson = table.Column<string>(type: "TEXT", nullable: true),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControlSequenceRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeviceAcquisitionStates",
                columns: table => new
                {
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ActivePath = table.Column<int>(type: "INTEGER", nullable: false),
                    ActivePathId = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    ChangedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ChangedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ActiveUnhealthySince = table.Column<long>(type: "INTEGER", nullable: true),
                    PrimaryHealthySince = table.Column<long>(type: "INTEGER", nullable: true),
                    ManualLock = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceAcquisitionStates", x => x.DeviceId);
                });

            migrationBuilder.CreateTable(
                name: "DeviceControlStates",
                columns: table => new
                {
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ChangedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ChangedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceControlStates", x => x.DeviceId);
                });

            migrationBuilder.CreateTable(
                name: "DowntimeEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LineId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ReasonId = table.Column<int>(type: "INTEGER", nullable: true),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    AlarmEventId = table.Column<int>(type: "INTEGER", nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Confirmed = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GatewayCommand",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    StreamId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    Revision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ProtectedExecutionToken = table.Column<string>(type: "TEXT", nullable: true),
                    ExecutionTokenHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ResultJson = table.Column<string>(type: "TEXT", nullable: true),
                    ReceiptHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    CompletedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayCommand", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GatewayDeviceHealth",
                columns: table => new
                {
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpectedRevision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    MonitoringSinceTs = table.Column<long>(type: "INTEGER", nullable: false),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ObservedRevision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ObservedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ReceivedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastPollTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Online = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    OfflineSinceTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayDeviceHealth", x => x.DeviceId);
                });

            migrationBuilder.CreateTable(
                name: "GatewayInbox",
                columns: table => new
                {
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    StreamId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                    PayloadHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PayloadBytes = table.Column<int>(type: "INTEGER", nullable: false),
                    ReceivedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    NextAttemptTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    DeadLetteredTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ProcessingError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayInbox", x => new { x.GatewayId, x.StreamId, x.Sequence });
                });

            migrationBuilder.CreateTable(
                name: "GatewayStream",
                columns: table => new
                {
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    StreamId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ReceivedThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    LastPayloadHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ProcessedThrough = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayStream", x => new { x.GatewayId, x.StreamId });
                });

            migrationBuilder.CreateTable(
                name: "KioskMonitorSessions",
                columns: table => new
                {
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    PlaylistId = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EnteredTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KioskMonitorSessions", x => x.SessionId);
                });

            migrationBuilder.CreateTable(
                name: "LocalControlCommand",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    ResultJson = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalControlCommand", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "McpIdempotencyRecord",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Tool = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ResultJson = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_McpIdempotencyRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MomentaryLeases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    ReleaseValue = table.Column<double>(type: "REAL", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    StartDeadlineTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    TargetDeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    TargetAddress = table.Column<int>(type: "INTEGER", nullable: true),
                    TargetDbNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    TargetBitOffset = table.Column<int>(type: "INTEGER", nullable: true),
                    TargetNodeId = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true),
                    TargetDataType = table.Column<int>(type: "INTEGER", nullable: true),
                    TargetScale = table.Column<double>(type: "REAL", nullable: true),
                    TargetOffset = table.Column<double>(type: "REAL", nullable: true),
                    TargetMinValue = table.Column<double>(type: "REAL", nullable: true),
                    TargetMaxValue = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MomentaryLeases", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OeeLineSample",
                columns: table => new
                {
                    LineId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    GoodCount = table.Column<double>(type: "REAL", nullable: true),
                    RejectCount = table.Column<double>(type: "REAL", nullable: true),
                    TotalCount = table.Column<double>(type: "REAL", nullable: true),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeLineSample", x => x.LineId);
                });

            migrationBuilder.CreateTable(
                name: "OeeRollup",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Granularity = table.Column<int>(type: "INTEGER", nullable: false),
                    BucketTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LineId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlannedMs = table.Column<long>(type: "INTEGER", nullable: false),
                    RunMs = table.Column<long>(type: "INTEGER", nullable: false),
                    DownMs = table.Column<long>(type: "INTEGER", nullable: false),
                    PlannedDownMs = table.Column<long>(type: "INTEGER", nullable: false),
                    FaultMs = table.Column<long>(type: "INTEGER", nullable: false),
                    FaultCount = table.Column<int>(type: "INTEGER", nullable: true),
                    SetupMs = table.Column<long>(type: "INTEGER", nullable: false),
                    GoodCount = table.Column<double>(type: "REAL", nullable: false),
                    RejectCount = table.Column<double>(type: "REAL", nullable: false),
                    ScrapCount = table.Column<double>(type: "REAL", nullable: false),
                    IdealCycleSec = table.Column<double>(type: "REAL", nullable: false),
                    TargetCount = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeRollup", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OeeRollupState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    WatermarkTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastRunTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RebuildFromTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeRollupState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OperationLog",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    OldValue = table.Column<string>(type: "TEXT", nullable: true),
                    NewValue = table.Column<string>(type: "TEXT", nullable: true),
                    Result = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    TargetType = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    TargetId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Details = table.Column<string>(type: "TEXT", nullable: true),
                    SourceId = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperationLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProductionBatches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BatchNumber = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitId = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    UnitName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    RecipeId = table.Column<int>(type: "INTEGER", nullable: false),
                    RecipeName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RecipeVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    SequenceId = table.Column<int>(type: "INTEGER", nullable: true),
                    SequenceName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RecipeDownloadId = table.Column<int>(type: "INTEGER", nullable: true),
                    ControlSequenceRunId = table.Column<int>(type: "INTEGER", nullable: true),
                    SequenceRequestId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    StartedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    StartedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProductionCountCorrection",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LineId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    PeriodFrom = table.Column<long>(type: "INTEGER", nullable: false),
                    PeriodTo = table.Column<long>(type: "INTEGER", nullable: false),
                    GoodDelta = table.Column<double>(type: "REAL", nullable: false),
                    RejectDelta = table.Column<double>(type: "REAL", nullable: false),
                    ScrapDelta = table.Column<double>(type: "REAL", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionCountCorrection", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualityInspection",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    BatchNo = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Product = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    Result = table.Column<int>(type: "INTEGER", nullable: false),
                    DefectCodeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Inspector = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    AmendmentReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    DeletedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    DeletedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    DeleteReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityInspection", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualityInspectionRevision",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InspectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    User = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    BeforeJson = table.Column<string>(type: "TEXT", nullable: true),
                    AfterJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityInspectionRevision", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecipeDownloads",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RecipeId = table.Column<int>(type: "INTEGER", nullable: false),
                    RecipeName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    TemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    RequestedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ApprovedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ApprovalId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    EndedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Written = table.Column<int>(type: "INTEGER", nullable: false),
                    ResultsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeDownloads", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportRuns",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    TemplateRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    TemplateName = table.Column<string>(type: "TEXT", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    PeriodKey = table.Column<string>(type: "TEXT", nullable: false),
                    FromTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ToTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Trigger = table.Column<string>(type: "TEXT", nullable: false),
                    GeneratedBy = table.Column<string>(type: "TEXT", nullable: false),
                    GeneratedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    TemplateJson = table.Column<string>(type: "TEXT", nullable: false),
                    DataJson = table.Column<string>(type: "TEXT", nullable: false),
                    XlsxPath = table.Column<string>(type: "TEXT", nullable: false),
                    XlsxSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    PdfPath = table.Column<string>(type: "TEXT", nullable: false),
                    PdfSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    PurgedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    XlsxSignature = table.Column<string>(type: "TEXT", nullable: true),
                    PdfSignature = table.Column<string>(type: "TEXT", nullable: true),
                    SignerThumbprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SignerSubject = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    SignedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    SignatureError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SpcSample",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChartId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Mean = table.Column<double>(type: "REAL", nullable: false),
                    Range = table.Column<double>(type: "REAL", nullable: false),
                    SubgroupSize = table.Column<int>(type: "INTEGER", nullable: false),
                    ValuesJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false, defaultValue: "[]"),
                    CenterLine = table.Column<double>(type: "REAL", nullable: true),
                    UpperControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    LowerControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    RangeCenter = table.Column<double>(type: "REAL", nullable: true),
                    RangeUpperControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    RangeLowerControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    RuleCodes = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    Cp = table.Column<double>(type: "REAL", nullable: true),
                    Cpk = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcSample", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SpcViolation",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChartId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    SampleId = table.Column<long>(type: "INTEGER", nullable: false),
                    Rule = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    AlarmEventId = table.Column<int>(type: "INTEGER", nullable: true),
                    RecoveredTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Message = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcViolation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TraceabilityAttempt",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ClosedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Reply = table.Column<int>(type: "INTEGER", nullable: false),
                    Acknowledged = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityAttempt", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TraceabilityPendingScan",
                columns: table => new
                {
                    JobId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityPendingScan", x => x.JobId);
                });

            migrationBuilder.CreateTable(
                name: "TraceabilityRecord",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CycleId = table.Column<Guid>(type: "TEXT", nullable: false),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    ValuesJson = table.Column<string>(type: "TEXT", nullable: false),
                    Outcome = table.Column<int>(type: "INTEGER", nullable: false),
                    Acknowledged = table.Column<bool>(type: "INTEGER", nullable: false),
                    Simulated = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmActivity",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AlarmEventId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    User = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmActivity", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlarmActivity_AlarmEvent_AlarmEventId",
                        column: x => x.AlarmEventId,
                        principalTable: "AlarmEvent",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AlarmNotificationLog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AlarmEventId = table.Column<int>(type: "INTEGER", nullable: false),
                    RouteId = table.Column<int>(type: "INTEGER", nullable: false),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Success = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmNotificationLog", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlarmNotificationLog_AlarmEvent_AlarmEventId",
                        column: x => x.AlarmEventId,
                        principalTable: "AlarmEvent",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NotificationOutbox",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DedupKey = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    AlarmEventId = table.Column<int>(type: "INTEGER", nullable: true),
                    ReportRunId = table.Column<long>(type: "INTEGER", nullable: true),
                    Recipients = table.Column<string>(type: "TEXT", nullable: true),
                    RouteId = table.Column<int>(type: "INTEGER", nullable: false),
                    ChannelId = table.Column<int>(type: "INTEGER", nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LeaseUntilTs = table.Column<long>(type: "INTEGER", nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    SentTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    FinishedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    AcknowledgedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    AcknowledgedBy = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationOutbox", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationOutbox_AlarmEvent_AlarmEventId",
                        column: x => x.AlarmEventId,
                        principalTable: "AlarmEvent",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GatewayArchiveCursor",
                columns: table => new
                {
                    GatewayId = table.Column<int>(type: "INTEGER", nullable: false),
                    StreamId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false),
                    Quality = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayArchiveCursor", x => new { x.GatewayId, x.StreamId, x.TagId });
                    table.ForeignKey(
                        name: "FK_GatewayArchiveCursor_GatewayStream_GatewayId_StreamId",
                        columns: x => new { x.GatewayId, x.StreamId },
                        principalTable: "GatewayStream",
                        principalColumns: new[] { "GatewayId", "StreamId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReportApprovals",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunId = table.Column<long>(type: "INTEGER", nullable: false),
                    Step = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Decision = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    ManifestJson = table.Column<string>(type: "TEXT", nullable: false),
                    Signature = table.Column<string>(type: "TEXT", nullable: false),
                    SignerThumbprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportApprovals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportApprovals_ReportRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "ReportRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmActivity_AlarmEventId_Ts",
                table: "AlarmActivity",
                columns: new[] { "AlarmEventId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_Category_StartTs",
                table: "AlarmEvent",
                columns: new[] { "Category", "StartTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_DeviceId_GatewayId",
                table: "AlarmEvent",
                columns: new[] { "DeviceId", "GatewayId" },
                unique: true,
                filter: "\"GatewayId\" IS NOT NULL AND \"DeviceId\" IS NOT NULL AND \"RuleId\" IS NULL AND \"TagId\" IS NULL AND \"EndTs\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_EndTs",
                table: "AlarmEvent",
                column: "EndTs");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_EndTs_StartTs",
                table: "AlarmEvent",
                columns: new[] { "EndTs", "StartTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_RuleId",
                table: "AlarmEvent",
                column: "RuleId");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_RuleId_StartTs",
                table: "AlarmEvent",
                columns: new[] { "RuleId", "StartTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_StartTs",
                table: "AlarmEvent",
                column: "StartTs");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvent_TagId_StartTs",
                table: "AlarmEvent",
                columns: new[] { "TagId", "StartTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmNotificationLog_AlarmEventId_RouteId_Action",
                table: "AlarmNotificationLog",
                columns: new[] { "AlarmEventId", "RouteId", "Action" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmRollup_Granularity_BucketTs_Source_Level",
                table: "AlarmRollup",
                columns: new[] { "Granularity", "BucketTs", "Source", "Level" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobSnapshots_JobId_Ts",
                table: "CalcJobSnapshots",
                columns: new[] { "JobId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobStates_JobId",
                table: "CalcJobStates",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_ControlLockouts_RemovedTs",
                table: "ControlLockouts",
                column: "RemovedTs");

            migrationBuilder.CreateIndex(
                name: "IX_ControlRequests_Status_ExpiresTs",
                table: "ControlRequests",
                columns: new[] { "Status", "ExpiresTs" });

            migrationBuilder.CreateIndex(
                name: "IX_ControlSequenceRuns_SequenceId_StartedTs",
                table: "ControlSequenceRuns",
                columns: new[] { "SequenceId", "StartedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceAcquisitionStates_ActivePath",
                table: "DeviceAcquisitionStates",
                column: "ActivePath");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceAcquisitionStates_ActivePathId",
                table: "DeviceAcquisitionStates",
                column: "ActivePathId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeEvent_AlarmEventId",
                table: "DowntimeEvent",
                column: "AlarmEventId");

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeEvent_LineId_EndTs",
                table: "DowntimeEvent",
                columns: new[] { "LineId", "EndTs" });

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeEvent_LineId_StartTs",
                table: "DowntimeEvent",
                columns: new[] { "LineId", "StartTs" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayCommand_GatewayId_SessionId_State_ExpiresTs",
                table: "GatewayCommand",
                columns: new[] { "GatewayId", "SessionId", "State", "ExpiresTs" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayDeviceHealth_GatewayId",
                table: "GatewayDeviceHealth",
                column: "GatewayId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayInbox_GatewayId_DeadLetteredTs",
                table: "GatewayInbox",
                columns: new[] { "GatewayId", "DeadLetteredTs" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayInbox_ReceivedTs",
                table: "GatewayInbox",
                column: "ReceivedTs");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayStream_GatewayId",
                table: "GatewayStream",
                column: "GatewayId");

            migrationBuilder.CreateIndex(
                name: "IX_KioskMonitorSessions_ExpiresTs",
                table: "KioskMonitorSessions",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_KioskMonitorSessions_UserId",
                table: "KioskMonitorSessions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_LocalControlCommand_CreatedTs",
                table: "LocalControlCommand",
                column: "CreatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_McpIdempotencyRecord_CreatedTs",
                table: "McpIdempotencyRecord",
                column: "CreatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_McpIdempotencyRecord_Tool_RequestId",
                table: "McpIdempotencyRecord",
                columns: new[] { "Tool", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MomentaryLeases_ExpiresTs",
                table: "MomentaryLeases",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_MomentaryLeases_TagId",
                table: "MomentaryLeases",
                column: "TagId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationOutbox_AlarmEventId",
                table: "NotificationOutbox",
                column: "AlarmEventId");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationOutbox_DedupKey",
                table: "NotificationOutbox",
                column: "DedupKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationOutbox_Status_NextAttemptTs",
                table: "NotificationOutbox",
                columns: new[] { "Status", "NextAttemptTs" });

            migrationBuilder.CreateIndex(
                name: "IX_OeeRollup_Granularity_BucketTs_LineId_ProductId",
                table: "OeeRollup",
                columns: new[] { "Granularity", "BucketTs", "LineId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OeeRollup_LineId_Granularity_BucketTs",
                table: "OeeRollup",
                columns: new[] { "LineId", "Granularity", "BucketTs" });

            migrationBuilder.CreateIndex(
                name: "IX_OperationLog_SourceId",
                table: "OperationLog",
                column: "SourceId",
                unique: true,
                filter: "\"SourceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OperationLog_Ts",
                table: "OperationLog",
                column: "Ts");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBatches_BatchNumber",
                table: "ProductionBatches",
                column: "BatchNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBatches_StartedTs",
                table: "ProductionBatches",
                column: "StartedTs");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBatches_Status",
                table: "ProductionBatches",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBatches_UnitId_InFlight",
                table: "ProductionBatches",
                column: "UnitId",
                unique: true,
                filter: "Status IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionBatches_UnitId_Status",
                table: "ProductionBatches",
                columns: new[] { "UnitId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionCountCorrection_LineId_PeriodFrom",
                table: "ProductionCountCorrection",
                columns: new[] { "LineId", "PeriodFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_AreaId_Ts",
                table: "QualityInspection",
                columns: new[] { "AreaId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_BatchNo_Ts",
                table: "QualityInspection",
                columns: new[] { "BatchNo", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_DefectCodeId",
                table: "QualityInspection",
                column: "DefectCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_DeviceId",
                table: "QualityInspection",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_Result_Ts",
                table: "QualityInspection",
                columns: new[] { "Result", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_Sn_Ts",
                table: "QualityInspection",
                columns: new[] { "Sn", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspection_TagId",
                table: "QualityInspection",
                column: "TagId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityInspectionRevision_InspectionId_Ts",
                table: "QualityInspectionRevision",
                columns: new[] { "InspectionId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_RecipeDownloads_RecipeId_CreatedTs",
                table: "RecipeDownloads",
                columns: new[] { "RecipeId", "CreatedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_RecipeDownloads_Status",
                table: "RecipeDownloads",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ReportApprovals_RunId_Ts",
                table: "ReportApprovals",
                columns: new[] { "RunId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportRuns_GeneratedTs",
                table: "ReportRuns",
                column: "GeneratedTs");

            migrationBuilder.CreateIndex(
                name: "IX_ReportRuns_TemplateId_PeriodKey_Version",
                table: "ReportRuns",
                columns: new[] { "TemplateId", "PeriodKey", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SpcSample_ChartId_Revision_Ts",
                table: "SpcSample",
                columns: new[] { "ChartId", "Revision", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcSample_ChartId_Ts",
                table: "SpcSample",
                columns: new[] { "ChartId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcViolation_AlarmEventId",
                table: "SpcViolation",
                column: "AlarmEventId");

            migrationBuilder.CreateIndex(
                name: "IX_SpcViolation_ChartId_RecoveredTs",
                table: "SpcViolation",
                columns: new[] { "ChartId", "RecoveredTs" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcViolation_ChartId_Ts",
                table: "SpcViolation",
                columns: new[] { "ChartId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcViolation_SampleId",
                table: "SpcViolation",
                column: "SampleId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_JobId",
                table: "TraceabilityAttempt",
                column: "JobId",
                unique: true,
                filter: "\"ClosedTs\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_AreaId_Outcome_Ts",
                table: "TraceabilityRecord",
                columns: new[] { "AreaId", "Outcome", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_AreaId_Ts",
                table: "TraceabilityRecord",
                columns: new[] { "AreaId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_CycleId",
                table: "TraceabilityRecord",
                column: "CycleId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_JobId",
                table: "TraceabilityRecord",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_Sn_Ts",
                table: "TraceabilityRecord",
                columns: new[] { "Sn", "Ts" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlarmActivity");

            migrationBuilder.DropTable(
                name: "AlarmNotificationLog");

            migrationBuilder.DropTable(
                name: "AlarmRollup");

            migrationBuilder.DropTable(
                name: "AlarmRollupState");

            migrationBuilder.DropTable(
                name: "AnnunciatorSilence");

            migrationBuilder.DropTable(
                name: "CalcJobSnapshots");

            migrationBuilder.DropTable(
                name: "CalcJobStates");

            migrationBuilder.DropTable(
                name: "ControlLockouts");

            migrationBuilder.DropTable(
                name: "ControlRequests");

            migrationBuilder.DropTable(
                name: "ControlSequenceRuns");

            migrationBuilder.DropTable(
                name: "DeviceAcquisitionStates");

            migrationBuilder.DropTable(
                name: "DeviceControlStates");

            migrationBuilder.DropTable(
                name: "DowntimeEvent");

            migrationBuilder.DropTable(
                name: "GatewayArchiveCursor");

            migrationBuilder.DropTable(
                name: "GatewayCommand");

            migrationBuilder.DropTable(
                name: "GatewayDeviceHealth");

            migrationBuilder.DropTable(
                name: "GatewayInbox");

            migrationBuilder.DropTable(
                name: "KioskMonitorSessions");

            migrationBuilder.DropTable(
                name: "LocalControlCommand");

            migrationBuilder.DropTable(
                name: "McpIdempotencyRecord");

            migrationBuilder.DropTable(
                name: "MomentaryLeases");

            migrationBuilder.DropTable(
                name: "NotificationOutbox");

            migrationBuilder.DropTable(
                name: "OeeLineSample");

            migrationBuilder.DropTable(
                name: "OeeRollup");

            migrationBuilder.DropTable(
                name: "OeeRollupState");

            migrationBuilder.DropTable(
                name: "OperationLog");

            migrationBuilder.DropTable(
                name: "ProductionBatches");

            migrationBuilder.DropTable(
                name: "ProductionCountCorrection");

            migrationBuilder.DropTable(
                name: "QualityInspection");

            migrationBuilder.DropTable(
                name: "QualityInspectionRevision");

            migrationBuilder.DropTable(
                name: "RecipeDownloads");

            migrationBuilder.DropTable(
                name: "ReportApprovals");

            migrationBuilder.DropTable(
                name: "SpcSample");

            migrationBuilder.DropTable(
                name: "SpcViolation");

            migrationBuilder.DropTable(
                name: "TraceabilityAttempt");

            migrationBuilder.DropTable(
                name: "TraceabilityPendingScan");

            migrationBuilder.DropTable(
                name: "TraceabilityRecord");

            migrationBuilder.DropTable(
                name: "GatewayStream");

            migrationBuilder.DropTable(
                name: "AlarmEvent");

            migrationBuilder.DropTable(
                name: "ReportRuns");
        }
    }
}
