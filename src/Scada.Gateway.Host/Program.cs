using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Text.Json;
using Scada.Core.Models;
using Scada.Gateway;
using Scada.Gateway.Hosting;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
GatewayAgentOptions options;
bool validateOnly, upgradeCheck;
string? quarantineAction;
try
{
    options = GatewayAgentConfiguration.Read(builder.Configuration);
    validateOnly = GatewayAgentConfiguration.ValidationRequested(args);
    upgradeCheck = GatewayAgentConfiguration.UpgradeValidationRequested(args);
    quarantineAction = GatewayAgentConfiguration.QuarantineAction(args);
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or System.Text.Json.JsonException)
{ Console.Error.WriteLine("网关配置无效：请检查 GatewayConfig 文件及 GatewayAgent 的中心地址、编号、密钥和目录参数。"); return 1; }
if (validateOnly && upgradeCheck)
{ Console.Error.WriteLine("ValidateConfig 与 ValidateUpgrade 不能同时使用。"); return 1; }
if (quarantineAction is not null)
{
    Directory.CreateDirectory(options.DataRoot);
    var quarantineStore = new GatewayAgentStore(Path.Combine(options.DataRoot, "gateway.db"), options.MaxPendingBytes, uploadBudget: options.UploadBudget());
    try
    {
        if (quarantineAction == "list")
        {
            var items = await quarantineStore.ListQuarantineAsync();
            var status = await quarantineStore.GetQuarantineStatusAsync();
            Console.WriteLine(JsonSerializer.Serialize(new { status.OpenCount, status.TotalCount, status.OldestOpenTs, Items = items }, GatewayProtocol.Json));
            return 0;
        }
        if (quarantineAction == "resolve")
        {
            var id = GatewayAgentConfiguration.QuarantineId(args);
            var resolved = await quarantineStore.ResolveQuarantineAsync(id, GatewayAgentConfiguration.QuarantineResolution(args));
            Console.WriteLine(resolved ? $"已标记隔离记录 #{id} 为已处理。" : $"未找到未处理的隔离记录 #{id}。");
            return resolved ? 0 : 2;
        }
        Console.Error.WriteLine("Quarantine 仅支持 list 或 resolve。");
        return 1;
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException)
    { Console.Error.WriteLine($"隔离记录处理失败：{ex.Message}"); return 1; }
}
var certificates = new GatewayClientCertificateSource(options);
try
{
    certificates.Load(required: true);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
{
    Console.Error.WriteLine($"网关客户端证书无效：{ex.Message}"); certificates.Dispose(); return 1;
}
if (validateOnly)
{
    var status = certificates.Status;
    Console.WriteLine(status is null
        ? $"网关配置校验通过：编号 {options.GatewayId}，服务 {options.ServiceName}；未启动采集。"
        : $"网关配置校验通过：编号 {options.GatewayId}，服务 {options.ServiceName}，客户端证书 {status.Thumbprint}（有效期至 {status.NotAfter:yyyy-MM-dd}）；未启动采集。");
    certificates.Dispose(); return 0;
}
if (upgradeCheck) { certificates.Dispose(); return GatewayUpgradeCheck.Run(options); }
Directory.CreateDirectory(options.DataRoot);
builder.AddGatewayTelemetry();
builder.Services.AddWindowsService(x => x.ServiceName = options.ServiceName);
builder.Services.Configure<HostOptions>(x => x.ShutdownTimeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(certificates);
if (certificates.Enabled) builder.Services.AddHostedService<GatewayCertificateMonitorService>();
var protection = builder.Services.AddDataProtection().SetApplicationName("Scada.Gateway")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataRoot, "keys")));
if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
builder.Services.AddSingleton(_ => new GatewayAgentStore(Path.Combine(options.DataRoot, "gateway.db"), options.MaxPendingBytes, uploadBudget: options.UploadBudget()));
builder.Services.AddSingleton<GatewayConfigurationCache>();
builder.Services.AddSingleton<IGatewayAcquisitionRuntime, GatewayAcquisitionRuntime>();
builder.Services.AddSingleton<GatewayAgentClient>();
builder.Services.AddSingleton<GatewayCommandRunner>();
builder.Services.AddSingleton<GatewayEngineeringRunner>();
builder.Services.AddSingleton(sp => new GatewayReleaseManager(options, null,
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GatewayReleaseManager>>()));
builder.Services.AddHostedService<GatewayAgentService>();
var host = builder.Build();
host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(certificates.Dispose);
var hostLifetime = host.Services.GetRequiredService<IHostLifetime>();
using var stopRegistration = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
{
    // A caught fatal error stops the host cleanly, but SCM still needs a failure
    // status to apply its configured non-crash recovery policy.
    if (OperatingSystem.IsWindows() && hostLifetime is Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceLifetime service)
        service.ExitCode = Environment.ExitCode;
});
await host.RunAsync();
return Environment.ExitCode;
