using System.Security.Cryptography;
using System.Text.Json;
using Scada.Core.Licensing;

// 厂商侧离线签发工具：私钥永远不进入客户现场，也不提交到仓库。
// keygen 生成 P-256 密钥对；issue 根据客户机器码签发；renew 按站点生成的离线续期/换机申请签发；inspect 校验已签发的激活码。

const string usage = """
用法：
  Scada.LicenseTool keygen --out <目录> [--kid <密钥编号>]
  Scada.LicenseTool issue  --key <私钥.pem> --machine <机器码> [--customer <客户>] [--license-id <编号>]
                           [--days <天数>] [--expires <yyyy-MM-dd>] [--devices <上限>] [--tags <上限>]
                           [--features <逗号分隔>] [--kid <密钥编号>] [--ledger <签发台账.jsonl>]
  Scada.LicenseTool renew  --key <私钥.pem> --request <续期申请.json> [--customer <客户>] [--license-id <编号>]
                           [--days <天数>] [--expires <yyyy-MM-dd>] [--devices <上限>] [--tags <上限>]
                           [--features <逗号分隔>] [--kid <密钥编号>] [--ledger <签发台账.jsonl>] [--allow-reissue]
  Scada.LicenseTool ledger --file <签发台账.jsonl>
  Scada.LicenseTool inspect --public <公钥.pem> --code <激活码>
  Scada.LicenseTool inspect --public <公钥.pem> --file <含激活码的文件>

renew 读取站点授权页导出的离线续期申请（续期/换机/恢复演练），校验校验码后按申请中的机器码离线签发；
同一条申请已出现在台账时拒绝重复签发（显式加 --allow-reissue 才重签），台账只保存响应 SHA-256 摘要。
恢复演练申请签发的激活码带演练标记，生产站点拒绝激活。
不带 --machine 时签发不绑定机器的授权（仅演示，客户现场会被拒绝绑定校验）。
""";

var command = args.Length > 0 ? args[0].ToLowerInvariant() : "";
var options = ParseOptions(args.Skip(1).ToArray());

try
{
    return command switch
    {
        "keygen" => Keygen(),
        "issue" => Issue(),
        "renew" => Renew(),
        "ledger" => Ledger(),
        "inspect" => Inspect(),
        _ => Fail(usage)
    };
}
catch (Exception ex) when (ex is IOException or CryptographicException or FormatException or ArgumentException)
{
    Console.Error.WriteLine($"错误：{ex.Message}");
    return 2;
}

int Keygen()
{
    var outDir = Required("--out");
    var kid = options.GetValueOrDefault("--kid") ?? "k1";
    Directory.CreateDirectory(outDir);
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var privatePath = Path.Combine(outDir, "private.pem");
    var publicPath = Path.Combine(outDir, "public.pem");
    File.WriteAllText(privatePath, key.ExportPkcs8PrivateKeyPem());
    File.WriteAllText(publicPath, key.ExportSubjectPublicKeyInfoPem());
    Console.WriteLine($"私钥：{privatePath}（离线保管，切勿随软件分发）");
    Console.WriteLine($"公钥：{publicPath}（内嵌到 Scada.Server）");
    Console.WriteLine($"kid ：{kid}");
    Console.WriteLine();
    Console.WriteLine("公钥内容：");
    Console.WriteLine(key.ExportSubjectPublicKeyInfoPem());
    return 0;
}

int Issue()
{
    var keyPath = Required("--key");
    using var signingKey = ECDsa.Create();
    signingKey.ImportFromPem(File.ReadAllText(keyPath));

    var now = DateTimeOffset.UtcNow;
    var expires = options.TryGetValue("--expires", out var dateText)
        ? DateTimeOffset.Parse(dateText + "T23:59:59Z")
        : now.AddDays(int.Parse(options.GetValueOrDefault("--days") ?? "365"));
    if (expires <= now)
    {
        return Fail("到期时间必须晚于当前时间");
    }

    var payload = new LicensePayload
    {
        KeyId = options.GetValueOrDefault("--kid") ?? "k1",
        LicenseId = options.GetValueOrDefault("--license-id") ?? $"SC-{now:yyyyMMdd}-{Random.Shared.Next(1000, 9999)}",
        Customer = options.GetValueOrDefault("--customer") ?? "",
        MachineId = NormalizeMachine(options.GetValueOrDefault("--machine") ?? ""),
        IssuedAt = now.ToUnixTimeSeconds(),
        ExpiresAt = expires.ToUnixTimeSeconds(),
        MaxDevices = int.Parse(options.GetValueOrDefault("--devices") ?? "0"),
        MaxTags = int.Parse(options.GetValueOrDefault("--tags") ?? "0"),
        Features = (options.GetValueOrDefault("--features") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    };

    var code = LicenseToken.Create(payload, signingKey);
    if (options.TryGetValue("--ledger", out var issueLedgerPath))
    {
        var record = LicenseIssuanceLedger.Create(null, "Direct", "", payload, code, DateTimeOffset.UtcNow);
        LicenseIssuanceLedger.Append(issueLedgerPath, record);
        Console.WriteLine($"台账    ：{issueLedgerPath}（响应摘要 {record.ResponseSha256[..12]}…）");
    }
    Console.WriteLine($"授权编号：{payload.LicenseId}");
    Console.WriteLine($"客户    ：{payload.Customer}");
    Console.WriteLine($"机器码  ：{payload.MachineId}");
    Console.WriteLine($"有效期至：{expires:yyyy-MM-dd HH:mm:ss} UTC（{Math.Max(0, (int)(expires - now).TotalDays)} 天）");
    Console.WriteLine($"上限    ：设备 {(payload.MaxDevices == 0 ? "不限" : payload.MaxDevices)}，测点 {(payload.MaxTags == 0 ? "不限" : payload.MaxTags)}");
    Console.WriteLine($"功能    ：{(payload.Features.Length == 0 ? "基础功能" : string.Join(", ", payload.Features))}");
    Console.WriteLine();
    Console.WriteLine(code);
    return 0;
}

int Renew()
{
    using var signingKey = ECDsa.Create();
    signingKey.ImportFromPem(File.ReadAllText(Required("--key")));

    var requestPath = Required("--request");
    // 与服务端一致的 Web 默认命名（camelCase + 大小写不敏感），续期申请 JSON 直接可读。
    var renewalJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var request = JsonSerializer.Deserialize<LicenseRenewalRequest>(File.ReadAllText(requestPath), renewalJson);
    if (request is null)
    {
        return Fail("续期申请文件无法解析");
    }
    if (!request.VerifyChecksum())
    {
        return Fail("续期申请校验码不匹配：文件可能被改动或传输损坏，请让站点重新生成");
    }

    var machine = LicenseEvaluation.NormalizeMachineId(request.MachineId);
    if (machine.Length == 0)
    {
        return Fail("续期申请缺少机器码");
    }

    var renewalLedgerPath = options.TryGetValue("--ledger", out var configuredLedger) ? configuredLedger : null;
    if (renewalLedgerPath is not null && !options.ContainsKey("--allow-reissue")
        && LicenseIssuanceLedger.FindByRequest(renewalLedgerPath, request.RequestId) is { } existing)
    {
        return Fail($"该申请已签发（授权编号 {existing.LicenseId}，签发于 {existing.IssuedAt:yyyy-MM-dd HH:mm} UTC）。如确需重签请让站点重新生成申请，或显式加 --allow-reissue。");
    }

    var now = DateTimeOffset.UtcNow;
    var expires = options.TryGetValue("--expires", out var dateText)
        ? DateTimeOffset.Parse(dateText + "T23:59:59Z")
        : now.AddDays(int.Parse(options.GetValueOrDefault("--days") ?? "365"));
    if (expires <= now)
    {
        return Fail("到期时间必须晚于当前时间");
    }

    // 续期默认沿用原授权编号（便于对账）；换机/演练或显式指定时发新编号。
    var defaultLicenseId = request.Purpose == LicenseRenewalPurpose.Renewal && !string.IsNullOrWhiteSpace(request.LicenseId)
        ? request.LicenseId!
        : $"SC-{now:yyyyMMdd}-{Random.Shared.Next(1000, 9999)}";
    var payload = new LicensePayload
    {
        KeyId = options.GetValueOrDefault("--kid") ?? "k1",
        LicenseId = options.GetValueOrDefault("--license-id") ?? defaultLicenseId,
        Customer = options.GetValueOrDefault("--customer") ?? request.Customer ?? "",
        MachineId = machine,
        IssuedAt = now.ToUnixTimeSeconds(),
        ExpiresAt = expires.ToUnixTimeSeconds(),
        MaxDevices = int.Parse(options.GetValueOrDefault("--devices") ?? "0"),
        MaxTags = int.Parse(options.GetValueOrDefault("--tags") ?? "0"),
        Features = (options.GetValueOrDefault("--features") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        RecoveryDrill = request.Purpose == LicenseRenewalPurpose.RecoveryDrill
    };

    var code = LicenseToken.Create(payload, signingKey);
    if (renewalLedgerPath is not null)
    {
        var record = LicenseIssuanceLedger.FromRequest(request, payload, code, DateTimeOffset.UtcNow);
        LicenseIssuanceLedger.Append(renewalLedgerPath, record);
        Console.WriteLine($"台账    ：{renewalLedgerPath}（申请 {record.RequestId} 已关联响应摘要 {record.ResponseSha256[..12]}…）");
    }
    Console.WriteLine($"申请编号：{request.RequestId}（{LicenseRenewalRequest.PurposeText(request.Purpose)}）");
    if (!string.IsNullOrWhiteSpace(request.PreviousMachineId))
        Console.WriteLine($"原机器码：{request.PreviousMachineId}");
    Console.WriteLine($"授权编号：{payload.LicenseId}");
    Console.WriteLine($"客户    ：{payload.Customer}");
    Console.WriteLine($"机器码  ：{payload.MachineId}");
    Console.WriteLine($"有效期至：{expires:yyyy-MM-dd HH:mm:ss} UTC（{Math.Max(0, (int)(expires - now).TotalDays)} 天）");
    Console.WriteLine($"上限    ：设备 {(payload.MaxDevices == 0 ? "不限" : payload.MaxDevices)}，测点 {(payload.MaxTags == 0 ? "不限" : payload.MaxTags)}");
    Console.WriteLine($"功能    ：{(payload.Features.Length == 0 ? "基础功能" : string.Join(", ", payload.Features))}");
    Console.WriteLine();
    Console.WriteLine(code);
    return 0;
}

int Ledger()
{
    var path = Required("--file");
    var records = LicenseIssuanceLedger.Read(path);
    if (records.Count == 0)
    {
        Console.WriteLine("签发台账为空");
        return 0;
    }
    foreach (var r in records)
    {
        var requestText = string.IsNullOrEmpty(r.RequestId) ? "直接签发" : r.RequestId;
        Console.WriteLine($"{r.RecordedAt:yyyy-MM-dd HH:mm} UTC | {r.Purpose} | 申请 {requestText} | {r.LicenseId} | {r.Customer} | 机 {r.MachineId}{(r.RecoveryDrill ? " | 演练" : "")} | 摘要 {r.ResponseSha256[..12]}…");
    }
    return 0;
}

int Inspect()
{
    var publicPath = Required("--public");
    using var verificationKey = ECDsa.Create();
    verificationKey.ImportFromPem(File.ReadAllText(publicPath));
    var code = options.TryGetValue("--code", out var inline)
        ? inline
        : File.ReadAllText(Required("--file")).Trim();
    var result = LicenseToken.Parse(code, verificationKey);
    if (!result.Valid)
    {
        Console.Error.WriteLine($"无效：{result.Error}");
        return 1;
    }

    var p = result.Payload!;
    Console.WriteLine($"有效：{p.LicenseId} / {p.Customer}");
    Console.WriteLine($"机器码：{p.MachineId}");
    Console.WriteLine($"签发：{DateTimeOffset.FromUnixTimeSeconds(p.IssuedAt):yyyy-MM-dd HH:mm:ss} UTC");
    Console.WriteLine($"到期：{DateTimeOffset.FromUnixTimeSeconds(p.ExpiresAt):yyyy-MM-dd HH:mm:ss} UTC");
    if (p.RecoveryDrill) Console.WriteLine("类型：恢复演练许可（生产站点拒绝激活）");
    return 0;
}

string Required(string name) =>
    options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new ArgumentException($"缺少参数 {name}\n\n{usage}");

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

// 机器码按 5 字符分组展示，粘贴时允许有空格/短横线。
static string NormalizeMachine(string machine) =>
    new(machine.Where(char.IsLetterOrDigit).ToArray());

static Dictionary<string, string> ParseOptions(string[] remainder)
{
    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < remainder.Length; i++)
    {
        var item = remainder[i];
        if (!item.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"无法识别的参数 {item}");
        }
        if (i + 1 >= remainder.Length || remainder[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            if (string.Equals(item, "--allow-reissue", StringComparison.OrdinalIgnoreCase))
            {
                map[item] = "true";
                continue;
            }
            throw new ArgumentException($"参数 {item} 缺少值");
        }
        map[item] = remainder[++i];
    }
    return map;
}