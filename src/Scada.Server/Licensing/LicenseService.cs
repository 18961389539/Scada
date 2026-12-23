using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Scada.Core.Licensing;
using Scada.Core.Options;
using Scada.Server.Services;

namespace Scada.Server.Licensing;

/// <summary>
/// 授权状态机：试用 → 激活 / 过期；每分钟复查一次，时钟回拨进入 Tampered。
/// 处置规则由 <see cref="LicensePolicy"/> 统一定义并随快照下发（<see cref="LicenseSnapshot.Impact"/>）：
/// 受限时网页接口与实时连接由闸门按能力分类拒绝，进入受限状态会主动断开已建立的实时会话；
/// 采集与历史继续，报警评估继续；写控制、导出与维护按能力处置。
/// 续期走离线流程：站点生成 <see cref="LicenseRenewalRequest"/>，厂商离线签发新激活码后激活。
/// </summary>
public sealed class LicenseService : BackgroundService, ILicenseEnforcement
{
    private const string EmbeddedPublicKeyResource = "Scada.Server.Licensing.license-public.pem";
    private const int MaxHistoryEntries = 50;

    private readonly object _sync = new();
    private readonly LicenseStateStore _store;
    private readonly LicenseOptions _options;
    private readonly ILogger<LicenseService> _logger;
    private readonly TimeProvider _time;
    private readonly ECDsa? _publicKey;
    private readonly string _machineId;
    private readonly string _siteName;
    private readonly SessionRegistry? _sessions;
    private LicenseStateFile _state;
    private DateTimeOffset _lastPersist = DateTimeOffset.MinValue;
    private bool _hasSnapshot;

    public LicenseService(
        IOptions<ScadaSettings> settings,
        IOptions<LicenseOptions> options,
        ILogger<LicenseService> logger,
        TimeProvider time,
        SessionRegistry? sessions = null,
        string? machineId = null)
    {
        _options = options.Value;
        _logger = logger;
        _time = time;
        _sessions = sessions;
        _siteName = settings.Value.SiteName;
        _store = new LicenseStateStore(settings.Value.ConfigDbPath);
        _machineId = machineId ?? MachineFingerprint.Compute();
        _publicKey = LoadPublicKey(_options.PublicKey);
        _state = _store.Load();
        _state.History ??= [];
        if (_state.TrialStartedAt <= 0)
        {
            _state.TrialStartedAt = _time.GetUtcNow().ToUnixTimeSeconds();
            _store.Save(_state);
        }
        Refresh(forcePersist: true);
    }

    /// <summary>当前授权快照；线程安全（中间件与端点共读）。</summary>
    public LicenseSnapshot Current { get; private set; } = null!;

    public string StatePath => _store.FilePath;

    /// <summary>进入受限状态时主动断开的实时会话数（恢复复核报告引用）。</summary>
    public int SessionsAbortedOnBlock { get; private set; }

    /// <summary>最近一次恢复复核报告；未执行过为 null。</summary>
    public LicenseRecoveryReport? LastRecovery
    {
        get { lock (_sync) return _state.LastRecovery; }
    }

    /// <summary>最近的事件历史（旧 → 新，最多 50 条）。</summary>
    public LicenseHistoryEntry[] History
    {
        get { lock (_sync) return _state.History.ToArray(); }
    }

    /// <summary>换机台账（旧 → 新）：新站激活换机许可时生成待核销记录，登记旧站停用凭证后才关闭。</summary>
    public LicenseMachineReplacement[] MachineReplacements
    {
        get { lock (_sync) return _state.MachineReplacements.ToArray(); }
    }

    private LicenseCapability[] AllowedWhenBlocked => _options.AllowedWhenBlocked ?? [];

    private (LicensePayload? Payload, string? Error) Check(string code)
    {
        if (_publicKey is null)
        {
            return (null, "服务端未配置授权公钥，无法校验激活码");
        }

        var parsed = LicenseToken.Parse(code, _publicKey);
        if (!parsed.Valid)
        {
            return (null, parsed.Error);
        }

        var payload = parsed.Payload!;
        if (payload.RecoveryDrill)
        {
            return (null, "恢复演练许可不能用于生产站点激活，请在隔离演练站点验证");
        }
        if (!LicenseEvaluation.MatchesMachine(payload, _machineId))
        {
            return (null, "激活码不属于本机，请用当前机器码重新签发");
        }
        if (LicenseEvaluation.IsExpired(payload, _time.GetUtcNow().ToUnixTimeSeconds()))
        {
            return (null, "激活码已过期");
        }
        return (payload, null);
    }

    // 只按签名解析现有激活码（不校验到期与机器），用于预览时判断续期/换机/缩短等变更类型。
    private LicensePayload? ParsePreviousPayload()
    {
        if (_publicKey is null || string.IsNullOrWhiteSpace(_state.ActivationCode)) return null;
        var parsed = LicenseToken.Parse(_state.ActivationCode, _publicKey);
        return parsed.Valid ? parsed.Payload : null;
    }

    /// <summary>只校验并解析激活码，不保存：激活会整体替换现有授权，先让管理员看清新授权的内容与变更类型。</summary>
    public (LicensePreview? Preview, string? Error) Preview(string code, int devices, int tags)
    {
        lock (_sync)
        {
            var (payload, error) = Check(code);
            if (payload is null) return (null, error);
            var previous = ParsePreviousPayload();
            var change = LicenseLifecycle.ClassifyChange(previous, payload, _machineId);
            var expires = DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt);
            var days = LicenseEvaluation.DaysRemaining(payload.ExpiresAt, _time.GetUtcNow().ToUnixTimeSeconds());
            var previousExpires = previous is null ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(previous.ExpiresAt);
            return (new LicensePreview(payload.LicenseId, payload.Customer, expires, days, payload.MaxDevices, payload.MaxTags, payload.Features ?? [],
                devices, tags, change, previous?.LicenseId, previousExpires), null);
        }
    }

    public (bool Ok, string? Error) Activate(string code)
    {
        lock (_sync)
        {
            var (payload, error) = Check(code);
            if (payload is null)
            {
                return (false, error);
            }

            var previous = ParsePreviousPayload();
            var change = LicenseLifecycle.ClassifyChange(previous, payload, _machineId);
            var nowUnix = _time.GetUtcNow().ToUnixTimeSeconds();
            if (change == LicenseChangeKind.MachineReplacement && previous is not null)
            {
                // 离线换机无法证明旧工控机已停止使用：只登记新站回执与待核销状态，绝不自动标记旧机已撤销。
                var receiptExpires = DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                _state.MachineReplacements ??= [];
                _state.MachineReplacements.Add(new LicenseMachineReplacement(
                    "MR-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)),
                    LicenseEvaluation.NormalizeMachineId(previous.MachineId).ToUpperInvariant(),
                    LicenseEvaluation.NormalizeMachineId(_machineId).ToUpperInvariant(),
                    payload.LicenseId,
                    $"新站已激活 {payload.LicenseId}，到期 {receiptExpires}，机器码 {_machineId}",
                    nowUnix,
                    MachineWriteOffStatus.Pending));
                if (_state.MachineReplacements.Count > 50)
                    _state.MachineReplacements.RemoveRange(0, _state.MachineReplacements.Count - 50);
            }
            _state.ActivationCode = code.Trim();
            // 重新激活是特权操作：允许把误判的时钟回拨状态恢复，但也意味着改时间不能单独解锁。
            _state.ClockTampered = false;
            _state.LastSeenUtc = nowUnix;
            var expiresText = DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt).ToString("yyyy-MM-dd");
            _store.Save(_state);
            var historyBefore = _state.History.Count;
            Refresh(forcePersist: true);
            // 激活/续期事件插在本次状态迁移（恢复/临期）事件之前，状态取激活后的实际状态。
            AddHistory(new LicenseHistoryEntry(nowUnix, LicenseHistoryEvents.ForChange(change), Current.Status.ToString(),
                payload.LicenseId, payload.Customer, $"{change}；到期 {expiresText}；机器码 {_machineId}"), historyBefore);
            _logger.LogInformation("授权已激活（{Change}）：{LicenseId} / {Customer}，到期 {ExpiresAt:yyyy-MM-dd}", change, payload.LicenseId,
                payload.Customer, DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt));
            return (true, null);
        }
    }

    /// <summary>
    /// 生成离线续期/换机/演练申请：断网站点把申请文本或 JSON 文件交给厂商，厂商离线签发绑定 <paramref name="purpose"/>
    /// 对应机器码的新激活码。任何状态（包括受限状态）都可生成，便于到期前或停机后准备材料。
    /// </summary>
    public LicenseRenewalRequest GenerateRenewalRequest(LicenseRenewalPurpose purpose, string? previousMachineId, string? note,
        int devices = 0, int tags = 0)
    {
        lock (_sync)
        {
            var snapshot = Current;
            var request = new LicenseRenewalRequest
            {
                RequestId = "LR-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)),
                Purpose = purpose,
                SiteName = _siteName,
                MachineId = _machineId,
                PreviousMachineId = (previousMachineId ?? "").Trim(),
                LicenseId = snapshot.LicenseId,
                Customer = snapshot.Customer,
                CurrentExpiresAt = snapshot.ExpiresAt,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                Devices = Math.Max(0, devices),
                Tags = Math.Max(0, tags),
                RequestedAt = _time.GetUtcNow()
            };
            return LicenseRenewalRequest.Sign(request);
        }
    }

    /// <summary>
    /// 登记旧站停用凭证并核销换机记录。凭证由交付人员线下核对后填写；系统不验证旧机是否真的停用，
    /// 只记录登记人、时间与凭证，供后续对账。
    /// </summary>
    public (LicenseMachineReplacement? Record, string? Error) RecordMachineWriteOffProof(string recordId, string proof, string operatorName, string? note)
    {
        lock (_sync)
        {
            var cleanedProof = (proof ?? "").Trim();
            if (cleanedProof.Length == 0) return (null, "请填写旧站停用凭证编号或说明");
            if (cleanedProof.Length > 200) return (null, "旧站停用凭证说明不能超过 200 个字符");
            var cleanedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (cleanedNote is { Length: > 300 }) return (null, "备注不能超过 300 个字符");
            var index = _state.MachineReplacements.FindIndex(item => item.Id == recordId);
            if (index < 0) return (null, "换机记录不存在");
            var existing = _state.MachineReplacements[index];
            if (existing.Status == MachineWriteOffStatus.Closed) return (null, "换机记录已核销");
            var nowUnix = _time.GetUtcNow().ToUnixTimeSeconds();
            var updated = existing with
            {
                Status = MachineWriteOffStatus.Closed,
                OldSiteDeactivationProof = cleanedProof,
                ClosedTs = nowUnix,
                ClosedBy = string.IsNullOrWhiteSpace(operatorName) ? "unknown" : operatorName.Trim(),
                Note = cleanedNote ?? existing.Note
            };
            _state.MachineReplacements[index] = updated;
            AddHistory(new LicenseHistoryEntry(nowUnix, LicenseHistoryEvents.MachineWriteOffClosed, Current.Status.ToString(),
                updated.LicenseId, Current.Customer, $"换机记录 {updated.Id}：旧机器码 {updated.PreviousMachineId} 登记停用凭证后核销"));
            _store.Save(_state);
            return (updated, null);
        }
    }

    /// <summary>按当前时间重新判定状态（读取快照前调用，保证界面看到的是最新状态而不是上一分钟的结果）。</summary>
    public void Reevaluate() => Refresh();

    /// <summary>记录恢复复核报告（由 <see cref="LicenseRecoveryVerifier"/> 在激活后或手动校验时写入）。</summary>
    public void RecordRecovery(LicenseRecoveryReport report)
    {
        lock (_sync)
        {
            _state.LastRecovery = report;
            _store.Save(_state);
        }
    }

    /// <summary>按能力面查询当前是否放行：登录/授权等恢复入口之外的一切能力都走这里。</summary>
    public bool Allows(LicenseCapability capability) =>
        LicensePolicy.Allows(Current.Status, capability, AllowedWhenBlocked);

    public bool OutputsAllowed => Allows(LicenseCapability.WriteControl);
    public string BlockMessage => string.IsNullOrWhiteSpace(Current.Message) ? "授权已锁定，不能下发" : Current.Message;
    public int MaxDevices => Current.MaxDevices;
    public int MaxTags => Current.MaxTags;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), _time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            Refresh();
        }
    }

    private void Refresh(bool forcePersist = false)
    {
        lock (_sync)
        {
            var previous = Current;
            var firstEvaluation = !_hasSnapshot;
            var now = _time.GetUtcNow();
            var nowUnix = now.ToUnixTimeSeconds();
            var trialEnd = DateTimeOffset.FromUnixTimeSeconds(_state.TrialStartedAt).AddDays(Math.Max(1, _options.TrialDays));

            if (_state.ClockTampered
                || LicenseEvaluation.IsClockRollback(nowUnix, _state.LastSeenUtc, _options.ClockSkewSeconds))
            {
                _state.ClockTampered = true;
                Current = Snapshot(LicenseStatus.Tampered, "检测到系统时间被回拨，授权已锁定；请校准时间后重新激活", null, trialEnd);
            }
            else if (!_options.Enabled)
            {
                Current = Snapshot(LicenseStatus.Active, "授权校验已关闭（Scada:License:Enabled=false）", null, trialEnd);
            }
            else if (_publicKey is null)
            {
                Current = Snapshot(LicenseStatus.Invalid, "服务端未配置授权公钥，全部功能不可用", null, trialEnd);
            }
            else if (!string.IsNullOrWhiteSpace(_state.ActivationCode))
            {
                var parsed = LicenseToken.Parse(_state.ActivationCode, _publicKey);
                var payload = parsed.Payload;
                if (!parsed.Valid || payload is null)
                {
                    Current = Snapshot(LicenseStatus.Invalid, parsed.Error ?? "激活码无效", null, trialEnd);
                }
                else if (payload.RecoveryDrill)
                {
                    Current = Snapshot(LicenseStatus.Invalid, "恢复演练许可不能在生产站点使用", payload, trialEnd);
                }
                else if (!LicenseEvaluation.MatchesMachine(payload, _machineId))
                {
                    Current = Snapshot(LicenseStatus.Invalid, "激活码与本机不匹配", payload, trialEnd);
                }
                else if (LicenseEvaluation.IsExpired(payload, nowUnix))
                {
                    Current = Snapshot(LicenseStatus.Expired, $"授权已于 {DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt):yyyy-MM-dd} 到期", payload, trialEnd);
                }
                else
                {
                    var days = LicenseEvaluation.DaysRemaining(payload.ExpiresAt, nowUnix);
                    var status = LicenseEvaluation.IsExpiringSoon(days, _options.WarningDays) ? LicenseStatus.ExpiringSoon : LicenseStatus.Active;
                    Current = Snapshot(status, status == LicenseStatus.ExpiringSoon ? $"授权将在 {days} 天后到期" : "授权有效", payload, trialEnd);
                }
            }
            else if (now >= trialEnd)
            {
                Current = Snapshot(LicenseStatus.Expired, $"试用期已于 {trialEnd:yyyy-MM-dd} 结束，请激活后继续使用", null, trialEnd);
            }
            else
            {
                var days = LicenseEvaluation.DaysRemaining(trialEnd.ToUnixTimeSeconds(), nowUnix);
                Current = Snapshot(LicenseStatus.Trial, $"试用中，剩余 {days} 天", null, trialEnd);
            }

            _hasSnapshot = true;
            var historyChanged = false;
            // 启动时发现激活码失效或时钟回拨：即使没有上一份快照也留下事件，便于现场对账。
            if (firstEvaluation && Current.Status is LicenseStatus.Invalid or LicenseStatus.Tampered)
            {
                var startupEvent = Current.Status == LicenseStatus.Invalid ? LicenseHistoryEvents.Invalid : LicenseHistoryEvents.Tampered;
                if (_state.History.Count == 0 || _state.History[^1].Event != startupEvent)
                {
                    AddHistory(new LicenseHistoryEntry(nowUnix, startupEvent, Current.Status.ToString(), null, null, Current.Message));
                    historyChanged = true;
                }
            }
            if (!firstEvaluation && previous is not null && previous.Status != Current.Status)
            {
                historyChanged = RecordTransition(previous, Current, nowUnix);
                if (!previous.Blocked && Current.Blocked)
                {
                    // 已建立的 SignalR 长连接不会自动再走闸门：进入受限状态必须主动断开，客户端重连时由闸门拒绝。
                    var aborted = _sessions?.AbortWhere(_ => true) ?? 0;
                    SessionsAbortedOnBlock = aborted;
                    _logger.LogWarning("授权进入受限状态 {Status}：{Message}；已断开实时会话 {Count} 个，按能力处置：{Denied}",
                        Current.Status, Current.Message, aborted,
                        string.Join(",", Current.Impact.Where(x => x.Current == LicenseDisposition.Denied).Select(x => x.Capability)));
                }
                else if (previous.Blocked && !Current.Blocked)
                {
                    _logger.LogInformation("授权已恢复 {Status}：{Message}", Current.Status, Current.Message);
                }
            }

            if (nowUnix > _state.LastSeenUtc)
            {
                _state.LastSeenUtc = nowUnix;
            }
            if (forcePersist || historyChanged || now - _lastPersist > TimeSpan.FromMinutes(5))
            {
                _store.Save(_state);
                _lastPersist = now;
            }

            if (previous?.Status != Current.Status || previous?.DaysRemaining != Current.DaysRemaining)
            {
                Log(Current);
            }
        }
    }

    private bool RecordTransition(LicenseSnapshot previous, LicenseSnapshot current, long nowUnix)
    {
        var evt = current.Status switch
        {
            LicenseStatus.ExpiringSoon => LicenseHistoryEvents.ExpiringSoon,
            LicenseStatus.Expired => LicenseHistoryEvents.Expired,
            LicenseStatus.Invalid => LicenseHistoryEvents.Invalid,
            LicenseStatus.Tampered => LicenseHistoryEvents.Tampered,
            _ => previous.Blocked && !current.Blocked ? LicenseHistoryEvents.Recovered : null
        };
        if (evt is null) return false;
        AddHistory(new LicenseHistoryEntry(nowUnix, evt, current.Status.ToString(), current.LicenseId, current.Customer, current.Message));
        return true;
    }

    private void AddHistory(LicenseHistoryEntry entry, int? insertAt = null)
    {
        if (insertAt is int index && index >= 0 && index <= _state.History.Count) _state.History.Insert(index, entry);
        else _state.History.Add(entry);
        if (_state.History.Count > MaxHistoryEntries)
        {
            _state.History.RemoveRange(0, _state.History.Count - MaxHistoryEntries);
        }
    }

    private LicenseSnapshot Snapshot(LicenseStatus status, string message, LicensePayload? payload, DateTimeOffset trialEnd)
    {
        var now = _time.GetUtcNow();
        var expires = payload is null ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(payload.ExpiresAt);
        // 试用期也要给出剩余天数与提醒节奏：前端按它决定何时弹提醒。
        var effectiveEnd = expires ?? trialEnd;
        var days = LicenseEvaluation.DaysRemaining(effectiveEnd.ToUnixTimeSeconds(), now.ToUnixTimeSeconds());
        var schedule = LicenseLifecycle.Reminders(effectiveEnd.ToUnixTimeSeconds(), now.ToUnixTimeSeconds(), _options.ReminderDays);
        return new LicenseSnapshot(
            status,
            _machineId,
            message,
            payload?.LicenseId,
            payload?.Customer,
            expires,
            days,
            payload?.MaxDevices ?? 0,
            payload?.MaxTags ?? 0,
            payload?.Features ?? (status == LicenseStatus.Trial ? LicenseFeatures.All : []),
            trialEnd,
            Math.Max(1, _options.TrialDays),
            LicensePolicy.Impact(status, AllowedWhenBlocked),
            schedule.Stages.ToArray(),
            schedule.NextDueAt,
            _options.RenewalContact ?? "");
    }

    private void Log(LicenseSnapshot snapshot)
    {
        if (snapshot.Status is LicenseStatus.Expired or LicenseStatus.Invalid or LicenseStatus.Tampered)
        {
            _logger.LogWarning("授权状态 {Status}：{Message}（机器码 {MachineId}）", snapshot.Status, snapshot.Message, snapshot.MachineId);
        }
        else if (snapshot.Status == LicenseStatus.ExpiringSoon)
        {
            _logger.LogWarning("授权状态 {Status}：{Message}", snapshot.Status, snapshot.Message);
        }
        else
        {
            _logger.LogInformation("授权状态 {Status}：{Message}", snapshot.Status, snapshot.Message);
        }
    }

    private static ECDsa? LoadPublicKey(string? configured)
    {
        var pem = configured;
        if (string.IsNullOrWhiteSpace(pem))
        {
            using var stream = typeof(LicenseService).Assembly.GetManifestResourceStream(EmbeddedPublicKeyResource);
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                pem = reader.ReadToEnd();
            }
        }
        if (string.IsNullOrWhiteSpace(pem)) return null;

        var key = ECDsa.Create();
        key.ImportFromPem(pem);
        return key;
    }
}