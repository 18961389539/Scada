using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Scada.Collector;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data;
using Scada.Data.RuntimeCleanup;
using Scada.Engine;
using Scada.Server.Ai;
using Scada.Server.Auth;
using Scada.Server.External;
using Scada.Server.External.Rest;
using Scada.Server.Hmi;
using Scada.Server.Hubs;
using Scada.Server.Licensing;
using Scada.Server.Mcp;
using Scada.Server.Screens;
using Scada.Server.Semantics;
using Scada.Server.Services;

namespace Scada.Server.Startup;

// 业务服务组合根：数据、采集、引擎、网关、对外接口、MCP/AI、实时推送与后台任务。
// 认证/鉴权/JWT/CORS 在 ScadaSecurityServices；二者都从 Program.cs 调用一次。
internal static class ScadaServerServices
{
    // HmiComponentManifest 的参数默认值使用 JsonElement；OpenAPI 对 Dictionary<string, JsonElement>
    // 默认生成无 additionalProperties 的空对象，前端契约会退化成 Record<string, never>。
    // 这里显式声明参数值为 JSON 标量，保持服务端模型与生成契约一致。
    private static Task NormalizeComponentParamValuesSchema(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken _)
    {
        if (context.JsonTypeInfo.Type == typeof(Dictionary<string, JsonElement>))
        {
            schema.Type = JsonSchemaType.Object;
            schema.AdditionalProperties = new OpenApiSchema
            {
                Type = JsonSchemaType.String | JsonSchemaType.Number | JsonSchemaType.Boolean
            };
        }
        return Task.CompletedTask;
    }

    public static void AddScadaServer(this WebApplicationBuilder builder)
    {
        builder.Services.AddScadaData(builder.Configuration);
        // 授权：试用 365 天。处置规则见 LicensePolicy / LicenseCapabilityMap：受限时闸门按能力拒绝 API 与实时连接并主动断开在线会话；
        // 写控制看 ILicenseEnforcement.OutputsAllowed；采集和历史继续。恢复后由 LicenseRecoveryVerifier 重新校验会话与未决操作。
        builder.Services.Configure<Scada.Server.Licensing.LicenseOptions>(builder.Configuration.GetSection("Scada:License"));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<Scada.Server.Licensing.LicenseService>();
        builder.Services.AddSingleton<Scada.Core.Licensing.ILicenseEnforcement>(sp => sp.GetRequiredService<Scada.Server.Licensing.LicenseService>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Licensing.LicenseService>());
        builder.Services.AddSingleton<Scada.Server.Licensing.LicenseRecoveryVerifier>();
        builder.Services.AddOptions<ScadaSettings>()
            .Validate(settings => !string.IsNullOrWhiteSpace(settings.SiteName) && settings.SiteName.Trim().Length <= 120,
                "Scada:SiteName must contain 1 to 120 characters.")
            .ValidateOnStart();
        // 主备：协调器同时是节点角色（INodeRole），采集、控制、通知、定时任务据此判断是否工作。未启用时恒为主机。
        builder.Services.AddOptions<Scada.Server.Ha.HaOptions>().Bind(builder.Configuration.GetSection("Ha"));
        builder.Services.AddSingleton<Scada.Server.Ha.HaReplication>();
        builder.Services.AddSingleton<Scada.Server.Ha.HaCoordinator>();
        builder.Services.AddSingleton<INodeRole>(sp => sp.GetRequiredService<Scada.Server.Ha.HaCoordinator>());
        builder.Services.AddSingleton<IRuntimeReplicationStatus>(sp => sp.GetRequiredService<Scada.Server.Ha.HaCoordinator>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Ha.HaCoordinator>());
        // 评审项 15：接管完整性核对。接管日志与核对报告日志共用状态目录；HaCoordinator 注入同一个日志/核对服务单例，
        // 在置主前采集基线并生成核对任务，由后台循环在接管后自动执行并产出差异报告。
        builder.Services.AddSingleton(sp =>
        {
            var haOptions = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Scada.Server.Ha.HaOptions>>().Value;
            var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ScadaSettings>>().Value;
            var dir = Scada.Server.Ha.HaPaths.ResolveStateDir(haOptions, settings);
            return new Scada.Server.Ha.HaTakeoverJournal(dir, sp.GetService<ILogger<Scada.Server.Ha.HaTakeoverJournal>>()).Load();
        });
        builder.Services.AddSingleton(sp =>
        {
            var haOptions = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Scada.Server.Ha.HaOptions>>().Value;
            var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ScadaSettings>>().Value;
            var dir = Scada.Server.Ha.HaPaths.ResolveStateDir(haOptions, settings);
            return new Scada.Server.Ha.TakeoverIntegrityJournal(dir, sp.GetService<ILogger<Scada.Server.Ha.TakeoverIntegrityJournal>>()).Load();
        });
        builder.Services.AddSingleton(sp =>
        {
            var haOptions = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Scada.Server.Ha.HaOptions>>().Value;
            var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ScadaSettings>>().Value;
            var dir = Path.Combine(Scada.Server.Ha.HaPaths.ResolveStateDir(haOptions, settings), "fault-drills");
            return new Scada.Server.Ha.HaFaultDrillArchive(
                dir, sp.GetService<ILogger<Scada.Server.Ha.HaFaultDrillArchive>>());
        });
        builder.Services.AddSingleton(sp => new Scada.Server.Ha.TakeoverIntegrityService(
            sp.GetRequiredService<IDbContextFactory<ConfigDbContext>>(),
            sp.GetRequiredService<IDbContextFactory<RuntimeDbContext>>(),
            sp.GetRequiredService<Scada.Server.Ha.TakeoverIntegrityJournal>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Scada.Server.Ha.HaOptions>>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ScadaSettings>>(),
            sp.GetRequiredService<Scada.Server.Ha.HaReplication>(),
            sp.GetRequiredService<Scada.Server.Ha.HaTakeoverJournal>(),
            sp.GetService<Scada.Engine.History.HistoryLossLog>(),
            sp.GetService<Scada.Engine.History.HistorySpool>(),
            sp.GetService<ILogger<Scada.Server.Ha.TakeoverIntegrityService>>()));
        builder.Services.AddHostedService<Scada.Server.Ha.TakeoverIntegrityWorker>();
        builder.Services.AddScadaCollector(builder.Configuration);
        builder.Services.AddSingleton<OpcCatalogService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<OpcCatalogService>());
        builder.Services.AddScadaEngine();
        builder.Services.AddOptions<QueryBudgetOptions>()
            .Bind(builder.Configuration.GetSection(QueryBudgetOptions.SectionName));
        builder.Services.AddSingleton<QueryConcurrencyBudget>();
        // P0-3 查询治理：统一分页上限、响应大小监控与后台导出任务。
        builder.Services.AddOptions<Scada.Server.Infrastructure.Query.QueryGovernanceOptions>()
            .Bind(builder.Configuration.GetSection(Scada.Server.Infrastructure.Query.QueryGovernanceOptions.SectionName));
        builder.Services.AddSingleton<Scada.Server.Infrastructure.Query.QueryGovernanceMonitor>();
        builder.Services.AddSingleton<Scada.Server.Infrastructure.Query.ExportJobService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Infrastructure.Query.ExportJobService>());
        // 评审项 09：AI / 脚本 / 历史查询 / 报表导出的统一成本限制（单用户与单站点并发、优先级、时间/内存/输出/行数预算与每日配额）。
        builder.Services.AddOptions<CostControlOptions>()
            .Bind(builder.Configuration.GetSection(CostControlOptions.SectionName));
        builder.Services.AddSingleton<CostControlService>();
        // 大范围历史查询自动转入的后台作业（低优先级、独立持久化、行数/输出大小/时间预算）。
        builder.Services.AddSingleton<HistoryJobService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<HistoryJobService>());
        builder.Services.AddSingleton<Scada.Server.Services.HealthSnapshotService>();
        builder.Services.AddSingleton<Scada.Server.Services.HandoverChecklistService>();
        builder.Services.AddSingleton<Scada.Server.Services.IProjectAcceptanceSystemProbe, Scada.Server.Services.ProjectAcceptanceSystemProbe>();
        builder.Services.AddSingleton<Scada.Server.Services.ProjectAcceptanceService>();
        builder.Services.AddSingleton<Scada.Server.Commissioning.CommissioningService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Commissioning.CommissioningService>());
        builder.Services.AddSingleton<Scada.Server.Manual.ManualService>();
        builder.Services.AddSingleton<Scada.Server.Services.AcceptanceCaseService>();
        builder.Services.AddSingleton<Scada.Server.Services.DeliveryChecklistService>();
        builder.Services.AddSingleton<Scada.Server.Ai.AiDiagnosisCaseService>();
        builder.Services.AddHostedService<Scada.Server.Ai.AiRepairEffectVerificationWorker>();
        builder.Services.AddSingleton<Scada.Server.Ai.IAiDiagnosisJobRunner, Scada.Server.Ai.AiDiagnosisJobRunner>();
        builder.Services.AddSingleton<Scada.Server.Ai.AiDiagnosisJobService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Ai.AiDiagnosisJobService>());
        builder.Services.AddSingleton<Scada.Server.Services.BusinessScenarioRunner>();
        builder.Services.AddSingleton<Scada.Server.Services.BusinessScenarioService>();
        builder.Services.AddSingleton<Scada.Server.Generation.ProjectGenerationService>();
        builder.Services.AddSingleton<Scada.Server.Services.ControlFieldCheckService>();
        builder.Services.AddSingleton<Scada.Server.Desktop.DesktopClientRegistry>();
        builder.Services.AddSingleton<HmiWorkstationPresenceService>();
        builder.Services.AddSingleton<Scada.Server.Desktop.DesktopClientMonitor>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Desktop.DesktopClientMonitor>());
        builder.Services.AddOptions<GatewaySettings>().Bind(builder.Configuration.GetSection("Gateway"))
            .Validate(x => x.LeaseSeconds is >= 15 and <= 120 && x.MaxInboxPendingBytes >= 1024 && x.CommandTimeoutMs is >= 100 and <= 120000
                && x.DeviceOfflineDelayMs is >= 0 and <= 300000 && x.DeviceStateGraceMs is >= 1000 and <= 300000
                && x.MaxInboxAttempts is >= 1 and <= 100 && x.InboxRetryBaseMs is >= 100 and <= 60000
                && x.InboxRetryMaxMs >= x.InboxRetryBaseMs && x.InboxRetryMaxMs <= 3600000
                && x.KeyRotationGraceSeconds is >= 60 and <= 7 * 86400
                && x.MtlsMode is GatewayMtlsMode.Transition or GatewayMtlsMode.Strict
                && x.CertExpiryWarnDays is >= 1 and <= 365 && x.CertRotationGraceSeconds is >= 60 and <= 30 * 86400
                && x.RevocationVersion >= 0 && x.ProxyClientCertHeader.Length is <= 64
                && x.MaxReleasePackageBytes is >= 1024 * 1024 and <= 2L * 1024 * 1024 * 1024
                && x.ReleaseOperationTimeoutSeconds is >= 60 and <= 7 * 86400,
                "网关租约须为 15～120 秒，收件箱限额至少 1024 字节，命令期限须为 100～120000 毫秒；离线延时须为 0～300000 毫秒，状态宽限须为 1000～300000 毫秒；收件箱最大尝试次数须为 1～100，重试基数须为 100～60000 毫秒且不高于重试上限（不超过 3600000 毫秒）；mTLS 到期预警须为 1～365 天，证书轮换宽限须为 60～2592000 秒；发布包上限须为 1 MiB～2 GiB，升级操作等待须为 60～604800 秒").ValidateOnStart();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<GatewaySettings>>().Value);
        builder.Services.AddSingleton<GatewayCenterService>();
        builder.Services.AddSingleton<Scada.Core.Acquisition.IGatewaySessionHealth>(sp => sp.GetRequiredService<GatewayCenterService>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<GatewayCenterService>());
        // 统一设备状态变更记录（评审项 05）：先注册接收端，采集引擎与网关协调器都投递到同一个历史服务。
        builder.Services.AddSingleton<DeviceStateHistoryService>();
        builder.Services.AddSingleton<IDeviceStateChangeSink>(sp => sp.GetRequiredService<DeviceStateHistoryService>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DeviceStateHistoryService>());
        builder.Services.AddSingleton<LocalCommandLedger>();
        builder.Services.AddSingleton<CommandTrackingService>();
        builder.Services.AddHostedService<LocalCommandLedgerReconciler>();
        builder.Services.AddSingleton<ICollectorControl, GatewayCollectorCoordinator>();

        builder.Services.AddOptions<Scada.Core.Options.ExternalIntegrationOptions>()
            .Bind(builder.Configuration.GetSection("External"))
            .ValidateOnStart();
        builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<Scada.Core.Options.ExternalIntegrationOptions>,
            Scada.Server.External.ExternalIntegrationOptionsValidator>();
        builder.Services.AddSingleton<ExternalApiKeyService>();
        builder.Services.AddSingleton<Scada.Server.External.Tcp.ExternalTcpHost>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.External.Tcp.ExternalTcpHost>());
        builder.Services.AddSingleton<Scada.Server.External.OpcUa.ExternalOpcUaHost>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.External.OpcUa.ExternalOpcUaHost>());
        // 反向下行：对外 Modbus TCP 从站与 IEC 104 从站。两者共用点表映射与同一条控制写回闭环。
        builder.Services.AddSingleton<Scada.Server.External.Slave.ExportPointMap>();
        builder.Services.AddSingleton<Scada.Server.External.Slave.ExportWriteRouter>();
        builder.Services.AddSingleton<Scada.Server.External.Slave.ModbusSlaveHost>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.External.Slave.ModbusSlaveHost>());
        builder.Services.AddSingleton<Scada.Server.External.Slave.Iec104ServerHost>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.External.Slave.Iec104ServerHost>());

        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });
        builder.Services.AddProblemDetails();
        // 审计发件箱的请求级补投：端点事务提交后、结果写出前把手工审计送到运行库。
        builder.Services.AddSingleton<AuditFlushFilter>();
        builder.Services.AddScadaMcp(builder.Configuration);
        // AI 只读 API：供大模型用 Function Calling 直接调用，与 MCP 共用数据与权限模型。
        builder.Services.Configure<Scada.Server.Ai.AiOptions>(builder.Configuration.GetSection("Scada:Ai"));
        builder.Services.AddOpenApi("v1", o =>
        {
            o.AddSchemaTransformer(NormalizeComponentParamValuesSchema);
            o.AddDocumentTransformer((doc, _, _) =>
            {
                doc.Info = new() { Title = "Scada External API", Version = "v1", Description = "Stable external integration contract under /api/v1. Internal UI uses /api/*." };
                return Task.CompletedTask;
            });
        });
        builder.Services.AddOpenApi("ai", o => o.AddDocumentTransformer((doc, _, _) =>
        {
            doc.Info = new() { Title = "Scada AI Read API", Version = "v1", Description = "Read-only endpoints under /api/ai for large-model tool calling. No endpoint in this group can change system state." };
            return Task.CompletedTask;
        }));
        // 外部集成专用 OpenAPI：只暴露 /api/v1，附带 API Key / Bearer 安全方案与弃用/版本策略。
        builder.Services.AddOpenApi("external-v1", o => o.AddDocumentTransformer((doc, _, _) =>
        {
            doc.Info = new()
            {
                Title = "Scada External REST API",
                Version = "1.0.0",
                Description = "Versioned external integration API under /api/v1. Authenticate with X-Api-Key or Authorization: Bearer scada_...; JWT is accepted only when External:Rest:AllowJwt is enabled. " +
                    "Rate limit headers: X-RateLimit-Limit/Remaining/Reset; tracing: X-Trace-Id; cursor pagination: X-Scada-More/X-Scada-Next; write idempotency: Idempotency-Key. " +
                    "Deprecation policy: deprecated endpoints return Deprecation, Sunset and Link (rel=successor-version), with at least 180 days notice."
            };
            foreach (var path in doc.Paths.Keys.Where(path => !path.StartsWith("/api/v1", StringComparison.OrdinalIgnoreCase)).ToArray())
                doc.Paths.Remove(path);
            doc.Servers = new List<Microsoft.OpenApi.OpenApiServer> { new() { Url = "/" } };
            doc.Components ??= new Microsoft.OpenApi.OpenApiComponents();
            doc.Components.SecuritySchemes ??= new Dictionary<string, Microsoft.OpenApi.IOpenApiSecurityScheme>();
            doc.Components.SecuritySchemes["ApiKey"] = new Microsoft.OpenApi.OpenApiSecurityScheme
            {
                Type = Microsoft.OpenApi.SecuritySchemeType.ApiKey,
                Name = "X-Api-Key",
                In = Microsoft.OpenApi.ParameterLocation.Header,
                Description = "External API key secret issued once at creation or rotation."
            };
            doc.Components.SecuritySchemes["Bearer"] = new Microsoft.OpenApi.OpenApiSecurityScheme
            {
                Type = Microsoft.OpenApi.SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "scada_... or JWT",
                Description = "Authorization: Bearer scada_... for API keys, or a login JWT when External:Rest:AllowJwt is true."
            };
            doc.Security = new List<Microsoft.OpenApi.OpenApiSecurityRequirement>
            {
                new()
                {
                    [new Microsoft.OpenApi.OpenApiSecuritySchemeReference("ApiKey", doc, null)] = new List<string>()
                },
                new()
                {
                    [new Microsoft.OpenApi.OpenApiSecuritySchemeReference("Bearer", doc, null)] = new List<string>()
                }
            };
            return Task.CompletedTask;
        }));

        builder.Services.AddSignalR(options =>
            {
                options.EnableDetailedErrors = builder.Environment.IsDevelopment();
                options.AddFilter<Scada.Server.Hubs.SignalRMetricsHubFilter>();
                // 放宽单帧上限，让超出单批规模（默认 500）的订阅/快照请求能到达 Hub 并得到明确错误，而不是被传输层模糊拒绝。
                options.MaximumReceiveMessageSize = 1024 * 1024;
            })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
                options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: true));
            });

        // 通知链与健康贡献者的显式工厂在 ScadaWiring：那边解释"为什么必须写 lambda"。
        builder.Services.AddScadaNotifications();
        builder.Services.AddScadaHealthContributors();
        builder.Services.AddHostedService<SignalRRealtimeBroadcaster>();
        builder.Services.AddSingleton<Scada.Data.IAuthorizationChangePublisher, Scada.Server.Auth.SignalRAuthorizationChangePublisher>();
        builder.Services.AddSingleton<ConfigReloader>();
        builder.Services.AddSingleton<Scada.Engine.Calculations.ICalcTagWriter, Scada.Engine.Calculations.ControlledCalcTagWriter>();
        builder.Services.Configure<Scada.Engine.Calculations.CSharpScriptOptions>(builder.Configuration.GetSection("Scada:CSharpScripts"));
        // 脚本宿主是懒加载单例：配置错误必须在这里暴露，否则要等到第一次有人用脚本才炸。
        builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<Scada.Engine.Calculations.CSharpScriptOptions>,
            Scada.Engine.Calculations.CSharpScriptOptionsValidator>();
        builder.Services.AddOptions<Scada.Engine.Calculations.CSharpScriptOptions>().ValidateOnStart();
        builder.Services.AddSingleton<Scada.Engine.Calculations.SerialProfileCatalog>();
        builder.Services.AddSingleton<Scada.Engine.Calculations.ISerialProfileCatalog>(sp => sp.GetRequiredService<Scada.Engine.Calculations.SerialProfileCatalog>());
        builder.Services.AddSingleton<Scada.Engine.Calculations.SerialProfileTelemetry>();
        builder.Services.AddSingleton<Scada.Engine.Calculations.ICSharpScriptRunner, Scada.Engine.Calculations.CSharpScriptHost>();
        builder.Services.AddSingleton<Scada.Server.Services.ScriptIsolationPolicyService>();
        builder.Services.AddSingleton<Scada.Engine.Calculations.ICSharpScriptLicense>(sp => new Scada.Server.Licensing.CSharpScriptLicenseGate(sp.GetRequiredService<Scada.Server.Licensing.LicenseService>()));
        builder.Services.AddSingleton<Scada.Engine.Calculations.CalcJobEngine>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Engine.Calculations.CalcJobEngine>());
        builder.Services.AddSingleton<Scada.Engine.Calculations.CalcJobConfiguration>();
        builder.Services.AddSingleton<Scada.Engine.Reports.ReportBuilder>();
        builder.Services.AddSingleton<Scada.Server.Projects.ProjectService>();
        builder.Services.AddSingleton<Scada.Server.Projects.IndustryPackService>();
        builder.Services.AddSingleton<Scada.Server.Projects.ProjectCloneService>();
        builder.Services.AddSingleton<Scada.Server.Projects.ProjectSyncService>();
        builder.Services.AddSingleton<Scada.Server.Localization.ProjectLocalizationService>();
        builder.Services.AddSingleton<Scada.Server.Reports.ReportSigner>();
        builder.Services.AddSingleton<Scada.Server.Reports.ReportArchiveService>();
        builder.Services.AddSingleton<Scada.Server.Reports.ReportJobService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Reports.ReportJobService>());
        // Prometheus 指标渲染：依赖走构造函数注入，端点只负责鉴权与内容类型。
        builder.Services.AddSingleton<Scada.Server.Reports.MetricsReport>();
        builder.Services.AddSingleton<Scada.Server.Reports.ReportScheduler>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Server.Reports.ReportScheduler>());
        builder.Services.AddSingleton<TagExcelService>();
        builder.Services.AddSingleton<AlarmRuleExcelService>();
        builder.Services.AddSingleton<Scada.Engine.Calculations.FactoryCalendarService>();
        builder.Services.AddSingleton<Scada.Core.Interfaces.IFactoryCalendar>(sp => sp.GetRequiredService<Scada.Engine.Calculations.FactoryCalendarService>());
        builder.Services.AddSingleton<Scada.Engine.Calculations.FactoryCalendarBindings>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scada.Engine.Calculations.FactoryCalendarBindings>());
        builder.Services.AddSingleton<ShiftTimeZoneService>();
        // 测点/设备写入的唯一落地点：REST 与 MCP 共用同一套校验顺序与落盘顺序。
        builder.Services.AddSingleton<TagCommandService>();
        builder.Services.AddSingleton<TagQueryService>();
        builder.Services.AddSingleton<TagUsageService>();
        builder.Services.AddSingleton<RuntimeCleanupRunner>();
        RuntimeCleanupExecutor.EnsureRegistered();
        builder.Services.AddSingleton<ScreenPublicationNotifier>();
        builder.Services.AddSingleton<HmiComponentCatalog>();
        builder.Services.AddSingleton<BusinessSemanticsService>();
        builder.Services.AddSingleton<ScreenValidationService>();
        builder.Services.AddSingleton<ScreenRuntimeHealth>();
        builder.Services.AddSingleton<Scada.Engine.Health.IHealthContributor>(sp => sp.GetRequiredService<ScreenRuntimeHealth>());
        builder.Services.AddSingleton<Scada.Data.Infrastructure.IConfiguredSerialProfiles, Scada.Engine.Calculations.ConfiguredSerialProfiles>();
        builder.Services.AddSingleton<DeviceCommandService>();
        builder.Services.AddSingleton<AlarmRuleCommandService>();
        builder.Services.AddSingleton<ScreenCommandService>();
        builder.Services.AddSingleton<AreaCommandService>();
        builder.Services.AddSingleton<DowntimeCommandService>();
builder.Services.AddSingleton<HmiLayoutCommandService>();
builder.Services.AddSingleton<ObjectTemplateCommandService>();
builder.Services.AddSingleton<ReportTemplateCommandService>();
        builder.Services.AddSingleton<ControlLockoutCommandService>();
        builder.Services.AddSingleton<Scada.Engine.Templates.ObjectTemplateService>();

        // 跨库一致性只读对账与授权修复（不自动修复，修复写审计且幂等）。
        builder.Services.AddSingleton<ConsistencyService>();
        builder.Services.AddHostedService<ConsistencyReconciliationWorker>();

        // 首屏 JS/CSS 与历史/报警等大 JSON 走 Brotli/Gzip；Hashed 静态资源可长期缓存。
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
            {
                "application/manifest+json",
                "image/svg+xml"
            });
        });
        builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
        builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
    }
}
