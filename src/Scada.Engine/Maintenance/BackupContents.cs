using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Versioning;
using Scada.Data;
using Scada.Data.Infrastructure;

namespace Scada.Engine.Maintenance;

public sealed partial class BackupService
{
    private static readonly string[] RestorableContentDirectories =
    [
        "hmi", "recipes", "scripts", "certificates", "configuration", "templates"
    ];

    private async Task<BackupContentCounts> WriteContentSnapshotsAsync(
        string staging, List<BackupFile> files, string configCopy, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.Combine(staging, "hmi"));
        Directory.CreateDirectory(Path.Combine(staging, "recipes"));
        Directory.CreateDirectory(Path.Combine(staging, "scripts"));
        Directory.CreateDirectory(Path.Combine(staging, "certificates"));
        Directory.CreateDirectory(Path.Combine(staging, "configuration"));
        Directory.CreateDirectory(Path.Combine(staging, "templates"));

        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseSqlite($"Data Source={configCopy};Mode=ReadOnly;Pooling=False").Options;
        await using var db = new ConfigDbContext(options);
        var generatedAt = DateTimeOffset.UtcNow;

        var screens = await db.ProcessScreens.AsNoTracking().OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.AreaId, x.FolderId, x.Name, x.DraftJson, x.PublishedName, x.PublishedJson,
            x.Revision, x.PublishedRevision, x.DraftDirty, x.UpdatedTs, x.UpdatedBy
        }).ToListAsync(cancellationToken);
        var folders = await db.ProcessScreenFolders.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var pageVersions = await db.ProcessScreenVersions.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "hmi/pages.json", new
        {
            schemaVersion = 1,
            generatedAt,
            screens,
            folders,
            versions = pageVersions
        }, files, cancellationToken);

        var library = await db.HmiLibrary.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var libraryVersions = await db.HmiLibraryVersions.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var layouts = await db.HmiLayouts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var layoutVersions = await db.HmiLayoutVersions.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var workstations = await db.HmiWorkstations.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var playlists = await db.KioskPlaylists.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var industryPacks = await db.InstalledIndustryPacks.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "hmi/resources.json", new
        {
            schemaVersion = 1,
            generatedAt,
            library,
            libraryVersions,
            layouts,
            layoutVersions,
            workstations,
            playlists,
            industryPacks
        }, files, cancellationToken);

        var recipeTemplates = await db.RecipeTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "recipes/templates.json", new
        {
            schemaVersion = 1,
            generatedAt,
            templates = recipeTemplates
        }, files, cancellationToken);
        var recipes = await db.Recipes.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var recipeVersions = await db.RecipeVersions.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "recipes/recipes.json", new
        {
            schemaVersion = 1,
            generatedAt,
            recipes,
            versions = recipeVersions
        }, files, cancellationToken);

        var scriptLibraries = await db.ScriptLibraries.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "scripts/libraries.json", new
        {
            schemaVersion = 1,
            generatedAt,
            libraries = scriptLibraries
        }, files, cancellationToken);
        var calcJobs = await db.CalcJobs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var publications = await db.CalcJobPublications.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var scriptJobs = calcJobs.Where(x => x.Kind is CalcJobKind.Script or CalcJobKind.CSharp).ToList();
        await WriteJsonPayloadAsync(staging, "scripts/jobs.json", new
        {
            schemaVersion = 1,
            generatedAt,
            jobs = calcJobs,
            scriptJobCount = scriptJobs.Count,
            publications
        }, files, cancellationToken);

        var alarmRules = await db.AlarmRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var alarmShelves = await db.AlarmShelves.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var alarmAnalytics = await db.AlarmAnalyticsConfigs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var notificationChannels = await db.NotificationChannels.AsNoTracking().OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.Name, x.Type, x.Enabled, x.SettingsJson, x.Revision,
            // SecretProtected 是加密后的凭据，不写入可读快照；真正恢复以 config.db + keys/ 为准。
            hasSecret = x.SecretProtected != null
        }).ToListAsync(cancellationToken);
        var notificationRoutes = await db.NotificationRoutes.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var dutyShifts = await db.DutyShifts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "configuration/alarm-rules.json", new
        {
            schemaVersion = 1,
            generatedAt,
            rules = alarmRules,
            shelves = alarmShelves,
            analytics = alarmAnalytics,
            notificationChannels,
            notificationRoutes,
            dutyShifts
        }, files, cancellationToken);

        var channels = await db.Channels.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var devices = await db.Devices.AsNoTracking().OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.Name, x.Protocol, x.Host, x.Port, x.StationNumber, x.ByteOrder,
            x.PollIntervalMs, x.TimeoutMs, x.Enabled, x.Critical, x.GatewayId, x.ChannelId,
            x.AreaId, x.DisabledSinceTs, x.SerialPort, x.BaudRate, x.DataBits, x.Parity,
            x.StopBits, x.Cpu, x.Rack, x.Slot, x.OpcEndpointUrl, x.OpcSecurityMode,
            x.OpcSecurityPolicy, x.OpcUserName, x.ProtocolOptions, x.SimulationEnabled,
            x.SimulationOptions, x.FailoverHoldMs, x.SwitchbackHoldMs, x.Revision
        }).ToListAsync(cancellationToken);
        var acquisitionPaths = await db.DeviceAcquisitionPaths.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var gateways = await db.Gateways.AsNoTracking().OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.Name, x.Enabled, x.LeaseUntilTs, x.LastSeenTs, x.AgentVersion,
            x.CapabilitiesJson, x.AppliedRevision, x.PendingBatches, x.PendingBytes,
            x.OldestPendingTs, x.LastError
        }).ToListAsync(cancellationToken);
        var gatewayConfigurations = await db.GatewayConfigurations.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "configuration/drivers.json", new
        {
            schemaVersion = 1,
            generatedAt,
            channels,
            devices,
            acquisitionPaths,
            gateways,
            gatewayConfigurations
        }, files, cancellationToken);

        var serialProfiles = await db.SerialProfiles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "configuration/protocols.json", new
        {
            schemaVersion = 1,
            generatedAt,
            deviceProtocols = devices.Select(x => new
            {
                x.Id, x.Name, x.Protocol, x.OpcEndpointUrl, x.OpcSecurityMode,
                x.OpcSecurityPolicy, x.OpcUserName, x.ProtocolOptions,
                x.SimulationEnabled, x.SimulationOptions
            }),
            channelProtocols = channels.Select(x => new { x.Id, x.Name, x.Protocol, x.Host, x.Port, x.SerialPort }),
            serialProfiles
        }, files, cancellationToken);

        var areas = await db.Areas.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var roles = await db.AccessRoles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var assignments = await db.UserRoleAssignments.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var users = await db.Users.AsNoTracking().OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.UserName, x.DisplayName, x.Role, x.Enabled, x.Locale,
            x.MustChangePassword, x.PasswordChangedTs, x.MfaEnabled, x.MfaEnrolledTs,
            hasPasswordHash = x.PasswordHash != "",
            hasMfaSecret = x.MfaSecretProtected != null
        }).ToListAsync(cancellationToken);
        var apiKeys = await db.ExternalApiKeys.AsNoTracking().OrderBy(x => x.Id).Select(x => new
        {
            x.Id, x.Name, x.KeyPrefix, x.KeyVersion, x.PreviousKeyExpiresTs, x.Scopes,
            x.AreaIdsJson, x.RateLimitPerMinute, x.Enabled, x.CreatedTs, x.CreatedBy,
            x.LastUsedTs, x.RevokedTs, x.Notes
        }).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "configuration/permissions.json", new
        {
            schemaVersion = 1,
            generatedAt,
            areas,
            roles,
            users,
            assignments,
            externalApiKeys = apiKeys
        }, files, cancellationToken);

        var objectTemplates = await db.ObjectTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var objectTemplateVersions = await db.ObjectTemplateVersions.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var objectInstances = await db.ObjectInstances.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var reportTemplates = await db.ReportTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await WriteJsonPayloadAsync(staging, "templates/project-templates.json", new
        {
            schemaVersion = 1,
            generatedAt,
            objectTemplates,
            objectTemplateVersions,
            objectInstances,
            reportTemplates
        }, files, cancellationToken);

        var devicesWithChannel = devices.Count + channels.Count + serialProfiles.Count;
        var protocolCount = devices.Select(x => x.Protocol).Distinct().Count() + serialProfiles.Count;
        return new BackupContentCounts(
            Devices: devices.Count,
            Tags: await db.Tags.CountAsync(cancellationToken),
            AlarmRules: alarmRules.Count,
            HmiPages: screens.Count,
            HmiResources: library.Count + layouts.Count,
            Recipes: recipes.Count,
            RecipeTemplates: recipeTemplates.Count,
            Scripts: scriptJobs.Count,
            ScriptLibraries: scriptLibraries.Count,
            Templates: objectTemplates.Count,
            Drivers: devicesWithChannel,
            ProtocolConfigs: protocolCount,
            Users: users.Count,
            Roles: roles.Count,
            RoleAssignments: assignments.Count,
            Areas: areas.Count);
    }

    private async Task<IReadOnlyList<BackupCertificateReference>> WriteCertificateReferencesAsync(
        string staging, List<BackupFile> files, string configCopy, CancellationToken cancellationToken)
    {
        var references = new List<BackupCertificateReference>();
        foreach (var directory in new[] { "keys", "opc-pki" })
        {
            var root = Path.Combine(staging, directory);
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(staging, file).Replace(Path.DirectorySeparatorChar, '/');
                references.Add(new BackupCertificateReference(
                    directory == "keys" ? "data-protection-key" : "opc-pki",
                    relative,
                    new FileInfo(file).Length,
                    Hash(file).ToLowerInvariant(),
                    Bundled: true));
            }
        }

        var configDirectory = Path.GetDirectoryName(Path.GetFullPath(_settings.ConfigDbPath))!;
        var reportCert = string.IsNullOrWhiteSpace(_settings.ReportSigningCertPath)
            ? Path.Combine(configDirectory, "keys", "report-signing.pfx")
            : Path.GetFullPath(_settings.ReportSigningCertPath);
        if (File.Exists(reportCert))
        {
            var bundled = reportCert.StartsWith(Path.GetFullPath(Path.Combine(configDirectory, "keys")) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
            var relative = bundled
                ? "keys/" + Path.GetRelativePath(Path.Combine(configDirectory, "keys"), reportCert).Replace(Path.DirectorySeparatorChar, '/')
                : "external/" + Path.GetFileName(reportCert);
            references.Add(new BackupCertificateReference(
                "report-signing-certificate",
                relative,
                new FileInfo(reportCert).Length,
                Hash(reportCert).ToLowerInvariant(),
                bundled,
                bundled ? null : "证书文件位于 keys/ 之外，需要按站点恢复清单在目标机补齐"));
        }

        // OPC UA 设备的端点/安全策略引用（不含任何口令）也进入证书引用清单，恢复后便于核对。
        if (File.Exists(configCopy))
        {
            try
            {
                var options = new DbContextOptionsBuilder<ConfigDbContext>()
                    .UseSqlite($"Data Source={configCopy};Mode=ReadOnly;Pooling=False").Options;
                await using var db = new ConfigDbContext(options);
                var opcDevices = await db.Devices.AsNoTracking()
                    .Where(x => x.Protocol == ProtocolType.OpcUa || x.Protocol == ProtocolType.OpcDa)
                    .OrderBy(x => x.Id)
                    .Select(x => new { x.Id, x.Name, x.Protocol, x.OpcEndpointUrl, x.OpcSecurityMode, x.OpcSecurityPolicy })
                    .ToListAsync(cancellationToken);
                foreach (var device in opcDevices)
                {
                    var material = $"{device.Protocol}|{device.OpcEndpointUrl}|{device.OpcSecurityMode}|{device.OpcSecurityPolicy}";
                    references.Add(new BackupCertificateReference(
                        "opc-device-security",
                        $"device:{device.Id}:{device.Name}",
                        material.Length,
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant(),
                        Bundled: true,
                        Note: device.OpcEndpointUrl));
                }
            }
            catch (SqliteException)
            {
                // 旧结构没有 OPC 字段时不影响证书引用快照生成。
            }
        }

        Directory.CreateDirectory(Path.Combine(staging, "certificates"));
        await WriteJsonPayloadAsync(staging, "certificates/references.json", new
        {
            schemaVersion = 1,
            generatedAt = DateTimeOffset.UtcNow,
            references
        }, files, cancellationToken);
        return references;
    }

    private static IReadOnlyList<BackupContentDescriptor> BuildContentDescriptors(BackupContentCounts counts, int historyFiles) =>
    [
        new("config", "配置数据库（设备/测点/报警/配方/脚本/模板/权限）", "config.db", 1),
        new("runtime", "运行数据库（报警事件/控制/报表/审计）", "runtime.db", 1),
        new("history", "历史数据库与暂存", "history/", historyFiles),
        new("hmi-pages", "HMI 页面", "hmi/pages.json", counts.HmiPages),
        new("hmi-resources", "HMI 资源", "hmi/resources.json", counts.HmiResources),
        new("recipes", "配方与版本", "recipes/", counts.Recipes + counts.RecipeTemplates),
        new("scripts", "脚本与脚本库", "scripts/", counts.Scripts + counts.ScriptLibraries),
        new("alarm-rules", "报警规则与通知路由", "configuration/alarm-rules.json", counts.AlarmRules),
        new("drivers", "驱动与通道配置", "configuration/drivers.json", counts.Drivers),
        new("protocols", "协议配置", "configuration/protocols.json", counts.ProtocolConfigs),
        new("permissions", "区域/用户/角色权限", "configuration/permissions.json", counts.Users + counts.Roles + counts.RoleAssignments),
        new("templates", "项目模板", "templates/project-templates.json", counts.Templates),
        new("certificates", "证书与密钥引用", "certificates/references.json", counts.CertificateReferences)
    ];

    private static BackupSystemVersion CurrentSystemVersion()
    {
        var assemblyVersion = typeof(BackupService).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        try
        {
            var build = BuildInfo.Current;
            return new BackupSystemVersion(
                string.IsNullOrWhiteSpace(build.Product) ? "Scada" : build.Product,
                ProductVersion.Current,
                build.Commit,
                build.BuildTime,
                assemblyVersion,
                build.Schema.Config,
                build.Schema.Runtime,
                build.Schema.History,
                build.Version);
        }
        catch
        {
            return new BackupSystemVersion("Scada", ProductVersion.Current, "unknown", DateTimeOffset.UtcNow.ToString("O"), assemblyVersion);
        }
    }

    private async Task<BackupDatabaseVersions?> CaptureDatabaseVersionsAsync(
        string staging, string configCopy, string runtimeCopy, CancellationToken cancellationToken)
    {
        BackupDatabaseVersion? config = null;
        if (File.Exists(configCopy))
        {
            config = await InspectDatabaseAsync(
                "config", "config.db", configCopy,
                path => new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>()
                    .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options),
                cancellationToken);
        }

        BackupDatabaseVersion? runtime = null;
        if (File.Exists(runtimeCopy))
        {
            runtime = await InspectDatabaseAsync(
                "runtime", "runtime.db", runtimeCopy,
                path => new RuntimeDbContext(new DbContextOptionsBuilder<RuntimeDbContext>()
                    .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options),
                cancellationToken);
        }

        var history = new List<BackupDatabaseVersion>();
        var historyRoot = Path.Combine(staging, "history");
        if (Directory.Exists(historyRoot))
        {
            foreach (var file in Directory.EnumerateFiles(historyRoot, "*.db", SearchOption.TopDirectoryOnly)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                history.Add(await InspectDatabaseAsync(
                    "history:" + name, "history/" + name, file,
                    path => new HistoryDbContext(new DbContextOptionsBuilder<HistoryDbContext>()
                        .UseSqlite($"Data Source={path};Mode=ReadOnly;Pooling=False").Options),
                    cancellationToken));
            }
        }

        return config is null && runtime is null && history.Count == 0
            ? null
            : new BackupDatabaseVersions(config, runtime, history);
    }

    private static async Task<BackupDatabaseVersion> InspectDatabaseAsync<TContext>(
        string database, string file, string path,
        Func<string, TContext> create, CancellationToken cancellationToken)
        where TContext : DbContext
    {
        if (!File.Exists(path))
            return new BackupDatabaseVersion(database, file, false, false, [], [], [], []);
        try
        {
            var quickCheck = QuickCheck(path);
            if (!string.Equals(quickCheck, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return new BackupDatabaseVersion(database, file, true, false, [], [], [], [],
                    $"PRAGMA quick_check 失败：{quickCheck}");
            }

            var hasHistory = HasTable(path, "__EFMigrationsHistory");
            await using var db = create(path);
            var known = db.Database.GetMigrations().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var applied = hasHistory
                ? (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).OrderBy(x => x, StringComparer.Ordinal).ToList()
                : [];
            var knownSet = known.ToHashSet(StringComparer.Ordinal);
            var appliedSet = applied.ToHashSet(StringComparer.Ordinal);
            var pending = known.Where(x => !appliedSet.Contains(x)).ToList();
            var unknown = applied.Where(x => !knownSet.Contains(x)).ToList();
            return new BackupDatabaseVersion(database, file, true, hasHistory, applied, known, pending, unknown);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BackupDatabaseVersion(database, file, true, false, [], [], [], [], ex.Message);
        }
    }

    private static string QuickCheck(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
    }

    private static bool HasTable(string path, string table)
    {
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name";
        command.Parameters.AddWithValue("$name", table);
        return command.ExecuteScalar() is not null;
    }

    private async Task WriteJsonPayloadAsync(
        string staging, string relativePath, object value, List<BackupFile> files, CancellationToken cancellationToken)
    {
        var fullPath = Path.Combine(staging, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllTextAsync(fullPath, JsonSerializer.Serialize(value, Json), cancellationToken);
        files.Add(Describe(staging, fullPath));
    }

    private async Task WriteChecksumsAsync(string staging, IReadOnlyList<BackupFile> files, CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(staging, "manifest.json");
        var allFiles = files
            .Append(new BackupFile("manifest.json", new FileInfo(manifestPath).Length, Hash(manifestPath)))
            .ToList();
        // 校验和覆盖 manifest.json、restore-plan.json 与全部载荷文件，但不包含 checksums.sha256 自身；
        // 只使用 manifest 登记过的文件，避免把 SQLite 临时 sidecar 纳入校验清单。
        var lines = allFiles
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .Select(x => $"{x.Sha256.ToLowerInvariant()}  {x.Path}")
            .ToList();
        var path = Path.Combine(staging, "checksums.sha256");
        await File.WriteAllTextAsync(path, string.Join('\n', lines) + "\n", new UTF8Encoding(false), cancellationToken);
    }
}
