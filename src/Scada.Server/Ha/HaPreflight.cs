using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Server.Ha;

public sealed record HaPreflightCheck(string Code, string Category, bool Ok, bool Blocking, string Message);
public sealed record HaPreflightReport(bool Enabled, bool Ready, bool Production, long CheckedTs, IReadOnlyList<HaPreflightCheck> Checks);

/// <summary>
/// 生产部署预检：只读评估，不修改配置、不启动/停止主备。确认对等连接保护、共享密钥与密钥环可用性、
/// 仲裁目录与状态目录可写；阻断项全部通过才算 Ready。接口：GET /api/ha/preflight。
/// </summary>
public sealed class HaPreflightService(
    IOptions<HaOptions> ha,
    IOptions<ScadaSettings> settings,
    IHostEnvironment environment,
    IDataProtectionProvider? protection = null)
{
    public const string PeerTransportCode = "peer_transport_protection";
    public const string SharedKeyCode = "shared_key";
    public const string KeyRingCertificateCode = "keyring_certificate";
    public const string KeyRingSentinelCode = "keyring_sentinel";
    public const string WitnessCode = "witness_directory";
    public const string StateDirCode = "state_dir";

    public HaPreflightReport Evaluate()
    {
        var options = ha.Value;
        var production = environment.IsProduction();
        var checks = new List<HaPreflightCheck>();
        if (!options.Enabled)
        {
            checks.Add(new("ha_mode", "deployment", true, false, "未启用主备（Ha:Enabled=false），跳过主备部署预检"));
            return new(false, true, production, ScadaTime.NowMs(), checks);
        }

        var peerOk = !HaPeerTransport.IsInsecurePeer(options.PeerUrl);
        checks.Add(new(PeerTransportCode, "transport", peerOk, true,
            peerOk
                ? $"对等连接已保护：{options.PeerUrl}"
                : $"对等连接未加密（{options.PeerUrl} 不是 HTTPS 或本机回环）。{HaPeerTransport.InsecureWarningMessage}"));

        var keyOk = !string.IsNullOrEmpty(options.SharedKey) && options.SharedKey.Length >= 32;
        checks.Add(new(SharedKeyCode, "secrets", keyOk, true,
            keyOk ? "Ha:SharedKey 已配置（至少 32 个字符）" : "Ha:SharedKey 缺失或不足 32 个字符，无法认证对端并保护密钥环"));

        var configPath = Path.GetFullPath(settings.Value.ConfigDbPath);
        var dataDir = Path.GetDirectoryName(configPath)!;
        var keysDir = Path.Combine(dataDir, "keys");
        var certificate = CheckCertificate(keysDir, options.SharedKey, options.SharedKeyPrevious);
        checks.Add(new(KeyRingCertificateCode, "secrets", certificate.Ok, true, certificate.Message));
        checks.Add(CheckSentinel(keysDir));

        if (string.IsNullOrWhiteSpace(options.WitnessPath))
        {
            checks.Add(options.AutoFailover
                ? new(WitnessCode, "witness", false, true, "已开启自动切换（Ha:AutoFailover=true）但未配置仲裁目录 Ha:WitnessPath，租约过期后不会自动接管")
                : new(WitnessCode, "witness", true, false, "未配置仲裁目录，仅支持手动切换/人工接管"));
        }
        else
        {
            var witness = ProbeDirectory(Path.GetFullPath(options.WitnessPath), "仲裁目录");
            checks.Add(new(WitnessCode, "witness", witness.Ok, true, witness.Message));
        }

        var stateDir = Path.GetFullPath(options.StateDir ?? Path.Combine(dataDir, "ha"));
        var state = ProbeDirectory(stateDir, "主备状态目录");
        checks.Add(new(StateDirCode, "storage", state.Ok, true, state.Message));

        return new(true, checks.All(x => !x.Blocking || x.Ok), production, ScadaTime.NowMs(), checks);
    }

    private static (bool Ok, string Message) CheckCertificate(string keysDir, string? sharedKey, string? sharedKeyPrevious)
    {
        var path = Path.Combine(keysDir, HaDataProtection.CertificateFileName);
        if (!File.Exists(path))
            return (false, $"未找到 Data Protection 密钥证书 {path}；主备启用后首次启动会生成，请确认 keys/ 已从主机同步");
        if (string.IsNullOrEmpty(sharedKey) || sharedKey.Length < 32)
            return (false, "Ha:SharedKey 无效，无法打开 Data Protection 密钥证书");
        if (!HaDataProtection.CanOpenCertificate(keysDir, sharedKey, sharedKeyPrevious))
            return (false, $"无法用 Ha:SharedKey（或轮换期 SharedKeyPrevious）打开密钥证书 {HaDataProtection.CertificateFileName}");
        var rotating = !HaDataProtection.CanOpenCertificate(keysDir, sharedKey) && HaDataProtection.CanOpenCertificate(keysDir, sharedKeyPrevious);
        return (true, rotating
            ? "密钥证书可由上一把共享密钥打开，将在启动时用当前密钥原子重加密（轮换过渡）"
            : "密钥证书可用（当前共享密钥可打开）");
    }

    private HaPreflightCheck CheckSentinel(string keysDir)
    {
        if (protection is null)
            return new(KeyRingSentinelCode, "secrets", false, false, "无法访问 Data Protection 服务，未能验证密钥环哨兵");
        var path = Path.Combine(keysDir, HaDataProtection.SentinelFileName);
        if (!File.Exists(path))
            return new(KeyRingSentinelCode, "secrets", false, false, $"尚未生成密钥环哨兵 {HaDataProtection.SentinelFileName}；请确认密钥环自检已运行");
        try
        {
            var text = File.ReadAllText(path);
            protection.CreateProtector(HaDataProtection.SentinelPurpose).Unprotect(text);
            return new(KeyRingSentinelCode, "secrets", true, true, "密钥环哨兵可解密，Data Protection 密钥可用");
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return new(KeyRingSentinelCode, "secrets", false, true,
                "密钥环哨兵无法解密：" + ex.Message + "。主备节点必须共用同一密钥环（keys/ 与 Ha:SharedKey）");
        }
    }

    private static (bool Ok, string Message) ProbeDirectory(string path, string label)
    {
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".ha-preflight-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return (true, $"{label}可写：{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (false, $"{label}不可写（{path}）：{ex.Message}");
        }
    }
}
