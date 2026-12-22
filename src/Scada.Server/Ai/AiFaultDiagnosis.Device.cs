using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Engine.Oee;

namespace Scada.Server.Ai;

public static partial class AiFaultDiagnosis
{
    private sealed record DeviceScore(Device Device, CollectorDeviceStatus Status, double LatencyPenalty, double Score, string AreaName);

    private static async Task<AiFaultDiagnosisResult> DeviceAsync(
        AiFaultDiagnosisRequest req, AccessContext access, IServiceProvider services, CancellationToken ct)
    {
        if (req.AreaId is <= 0) return AiFaultDiagnosisResult.Fail(400, "areaId 必须大于 0");
        if (req.DeviceId is <= 0) return AiFaultDiagnosisResult.Fail(400, "deviceId 必须大于 0");
        var top = Math.Clamp(req.Top ?? 5, 1, 20);

        var oee = services.GetRequiredService<OeeService>();
        var zone = oee.Zone;
        var now = ScadaTime.NowMs();
        var cfgFactory = services.GetRequiredService<IDbContextFactory<ConfigDbContext>>();
        await using var cfg = await cfgFactory.CreateDbContextAsync(ct);

        if (req.AreaId is int requestedArea && !access.Has(Permission.View, requestedArea))
            return AiFaultDiagnosisResult.Fail(403, $"无权访问区域：{requestedArea}");

        var allDevices = await cfg.Devices.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var areaNames = await cfg.Areas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var b = new ReportBuilder(AiFaultDiagnosisKinds.Device, req.Question!, now, now, zone, now);
        const string basis = "当前时刻采集器状态快照（ICollectorControl.GetStatuses），非历史区间统计";

        List<Device> visible;
        if (req.DeviceId is int did)
        {
            var device = allDevices.FirstOrDefault(x => x.Id == did);
            if (device is null) return AiFaultDiagnosisResult.Fail(404, $"设备不存在：{did}");
            if (!access.Has(Permission.View, device.AreaId)) return AiFaultDiagnosisResult.Fail(403, $"无权访问设备：{did}");
            visible = [device];
        }
        else
        {
            visible = allDevices.Where(x => access.Has(Permission.View, x.AreaId)).ToList();
            if (req.AreaId is int area) visible = visible.Where(x => x.AreaId == area).ToList();
        }

        b.Source("设备配置", "config", visible.Count, "Devices", "/api/devices", "仅统计当前账号可见区域内的设备");
        if (visible.Count == 0)
            return Insufficient(b, "当前账号可见范围内没有设备配置，无法评估通信质量。", "no_devices", "无可见设备", basis);

        var enabled = visible.Where(x => x.Enabled).ToList();
        var disabled = visible.Where(x => !x.Enabled).ToList();
        foreach (var d in visible)
            b.Device(new AiDiagnosisDevice(d.Id, d.Name, d.AreaId, areaNames.GetValueOrDefault(d.AreaId), d.Enabled ? "device" : "device-disabled"));

        if (enabled.Count == 0)
        {
            b.Gap("all_devices_disabled", $"{disabled.Count} 台可见设备均已停用，没有启用设备参与通信质量评估");
            return Insufficient(b, "当前账号可见的设备均已停用，没有启用设备可评估通信质量。", "no_enabled_devices", "启用设备 0 台", basis);
        }

        var collector = services.GetService<ICollectorControl>();
        if (collector is null)
        {
            b.Gap("collector_unavailable", "采集控制服务（ICollectorControl）未注册，无法读取设备通信状态快照");
            return Insufficient(b, "采集服务不可用，无法读取设备通信状态快照（不影响采集与设备运行本身）。", "collector_unavailable", "采集状态快照不可用", basis);
        }

        IReadOnlyList<CollectorDeviceStatus> statuses;
        try
        {
            statuses = collector.GetStatuses() ?? [];
        }
        catch (Exception)
        {
            b.Gap("collector_status_unavailable", "读取采集器状态快照时发生异常，本次不输出设备通信排名");
            return Insufficient(b, "读取采集器状态快照失败，数据不足，无法判断哪台设备通信质量最差（不影响采集与设备运行）。",
                "collector_status_unavailable", "采集状态快照读取失败", basis);
        }

        b.Source("采集器状态快照", "realtime", statuses.Count, "CollectorDeviceStatus", "/api/collector/status",
            $"快照读取时间 {LocalTime(now, zone)}；包含所有已加载设备的当前状态", now, now);

        var statusByDevice = new Dictionary<int, CollectorDeviceStatus>();
        foreach (var s in statuses) statusByDevice[s.DeviceId] = s; // 同一设备若出现多条，取最后一条（最新）
        var missing = enabled.Where(d => !statusByDevice.ContainsKey(d.Id)).ToList();

        // 确定性评分规则（分值越高通信质量越差）：
        // 离线 10000 + 通信失败×10 + 超时×5 + 重连×2 + 周期超时惩罚(0~100) + 存在错误文本 5。
        DeviceScore Score(Device d)
        {
            var s = statusByDevice[d.Id];
            var poll = Math.Max(1, d.PollIntervalMs);
            var over = s.LastCycleMs > poll ? (s.LastCycleMs - poll) / poll : 0;
            var latencyPenalty = Math.Min(100, Math.Round(over * 10, 2));
            var score = (s.Online ? 0 : 10000) + s.CommFailures * 10 + s.TimeoutCount * 5 + s.ReconnectAttempts * 2
                        + latencyPenalty + (string.IsNullOrWhiteSpace(s.Error) ? 0 : 5);
            return new DeviceScore(d, s, latencyPenalty, Math.Round(score, 2), areaNames.GetValueOrDefault(d.AreaId) ?? "");
        }

        var evaluated = enabled.Where(d => statusByDevice.ContainsKey(d.Id)).Select(Score)
            .OrderByDescending(x => x.Score).ThenByDescending(x => x.Status.CommFailures).ThenByDescending(x => x.Status.TimeoutCount)
            .ThenBy(x => x.Device.Id).ToList();

        if (missing.Count > 0)
        {
            b.Gap("missing_status", $"{missing.Count} 台启用设备没有采集器状态快照：{string.Join("、", missing.Take(10).Select(x => x.Name))}{(missing.Count > 10 ? " 等" : "")}");
            b.Confirm("确认缺失状态快照的设备", $"{missing.Count} 台启用设备（{string.Join("、", missing.Take(10).Select(x => x.Name))}）未出现在采集器状态快照中，可能是采集服务未加载或设备已停用，未参与通信质量排名。",
                [], "/devices");
        }
        if (disabled.Count > 0)
        {
            b.Gap("disabled_devices_excluded", $"{disabled.Count} 台停用设备未参与通信质量排名：{string.Join("、", disabled.Take(10).Select(x => x.Name))}");
            b.Confirm("停用设备未参与排名", $"可见范围内有 {disabled.Count} 台停用设备（{string.Join("、", disabled.Take(10).Select(x => x.Name))}），其通信质量未评估。", [], "/devices");
        }

        if (evaluated.Count == 0)
            return Insufficient(b, "可见的启用设备在采集器状态快照中均没有记录，采集服务可能未运行或设备未被采集器加载，无法判断通信质量。",
                "no_status_snapshot", "启用设备均无状态快照", basis);

        var worst = evaluated[0];
        var staleBefore = now - Math.Max(5L * worst.Device.PollIntervalMs, 60_000L);
        var worstStatusTs = worst.Status.StatusTs ?? worst.Status.LastPollTs;
        var worstStale = worstStatusTs > 0 && worstStatusTs < staleBefore;
        if (worstStale)
        {
            b.Gap("stale_status_snapshot", $"最差设备 {worst.Device.Name} 的状态快照时间 {LocalTime(worstStatusTs, zone)} 已超过 5 个轮询周期/60 秒未更新");
            b.Confirm("确认状态快照是否过期", $"{worst.Device.Name} 的状态快照更新于 {LocalTime(worstStatusTs, zone)}，可能已过期，请确认采集器是否仍在运行。",
                [], "/devices");
        }

        static Dictionary<string, double> ScoreMetrics(DeviceScore x) => new()
        {
            ["score"] = x.Score, ["online"] = x.Status.Online ? 1 : 0, ["commFailures"] = x.Status.CommFailures,
            ["timeoutCount"] = x.Status.TimeoutCount, ["reconnectAttempts"] = x.Status.ReconnectAttempts,
            ["lastCycleMs"] = Math.Round(x.Status.LastCycleMs, 2), ["latencyPenalty"] = x.LatencyPenalty,
            ["tagCount"] = x.Status.TagCount, ["hasError"] = string.IsNullOrWhiteSpace(x.Status.Error) ? 0 : 1
        };

        var detailCount = Math.Min(evaluated.Count, Math.Max(top, 3));
        var scoreEv = new Dictionary<int, string>();
        foreach (var x in evaluated.Take(detailCount))
        {
            var s = x.Status;
            var ts = s.StatusTs ?? s.LastPollTs;
            var refId = x.Device.Id.ToString(CultureInfo.InvariantCulture);
            scoreEv[x.Device.Id] = b.Evidence(
                $"{x.Device.Name}（{x.AreaName}）：通信质量扣分 {Num(x.Score)} 分——{(s.Online ? "在线" : "离线")}，通信失败 {s.CommFailures} 次，超时 {s.TimeoutCount} 次，重连 {s.ReconnectAttempts} 次，最近采集周期 {Num2(s.LastCycleMs)} ms / 轮询间隔 {x.Device.PollIntervalMs} ms（延迟惩罚 {Num2(x.LatencyPenalty)}），错误：{(string.IsNullOrWhiteSpace(s.Error) ? "无" : s.Error)}，错误归因 {s.ErrorCause}，最近轮询 {LocalTime(s.LastPollTs, zone)}。",
                "comm_quality_score", x.Score, "分", "CollectorDeviceStatus", refId, ts > 0 ? ts : null,
                $"/devices?deviceId={x.Device.Id}", "/api/collector/status", ScoreMetrics(x),
                [new AiFaultDiagnosisRecordRef("CollectorDeviceStatus", refId, ts > 0 ? ts : null, $"{x.Device.Name} 通信状态快照",
                    $"/devices?deviceId={x.Device.Id}", "/api/collector/status")]);
        }

        var worstEv = scoreEv[worst.Device.Id];
        var worstOnlineText = worst.Status.Online ? "在线" : "离线";
        if (worst.Score <= 0)
        {
            b.Finding("all_comm_healthy", "info", "所有启用设备的通信质量评分均为 0（正常）",
                $"{evaluated.Count} 台有状态快照的启用设备均在线，且无通信失败、超时、重连、周期超时或错误信息；所有设备并列 0 分，按设备 ID 升序排列第一的是 {worst.Device.Name}。",
                scoreEv.Values.ToArray());
        }
        else
        {
            b.Finding("worst_comm_device", worst.Status.Online ? "warning" : "critical",
                $"通信质量最差：{worst.Device.Name}（{Num(worst.Score)} 分）",
                $"{worst.Device.Name}（{worst.AreaName}）当前{worstOnlineText}，通信质量扣分 {Num(worst.Score)} 分：通信失败 {worst.Status.CommFailures} 次、超时 {worst.Status.TimeoutCount} 次、重连 {worst.Status.ReconnectAttempts} 次、最近采集周期 {Num2(worst.Status.LastCycleMs)} ms（轮询 {worst.Device.PollIntervalMs} ms，延迟惩罚 {Num2(worst.LatencyPenalty)}）" +
                (string.IsNullOrWhiteSpace(worst.Status.Error) ? "。" : $"，错误：{worst.Status.Error}（{worst.Status.ErrorCause}）。"),
                worstEv);
            if (evaluated.Count > 1)
                b.Finding("comm_ranking", "info", $"通信质量排名前 {Math.Min(top, evaluated.Count)}（分数越高越差）",
                    string.Join("；", evaluated.Take(top).Select(x => $"{x.Device.Name} {Num(x.Score)} 分")),
                    evaluated.Take(top).Where(x => scoreEv.ContainsKey(x.Device.Id)).Select(x => scoreEv[x.Device.Id]).ToArray());
        }

        // 可能原因及排序：按最差设备各扣分项对总分的贡献降序。
        if (worst.Score > 0)
        {
            var s = worst.Status;
            var parts = new List<(string Name, double Contribution, string Detail)>();
            if (!s.Online) parts.Add(("设备离线", 10000, "采集器标记设备离线，扣分 10000"));
            if (s.CommFailures > 0) parts.Add(("通信失败累计", s.CommFailures * 10, $"累计通信失败 {s.CommFailures} 次 × 10 分 = {Num(s.CommFailures * 10)} 分"));
            if (s.TimeoutCount > 0) parts.Add(("通信超时累计", s.TimeoutCount * 5, $"累计超时 {s.TimeoutCount} 次 × 5 分 = {Num(s.TimeoutCount * 5)} 分"));
            if (s.ReconnectAttempts > 0) parts.Add(("重连尝试累计", s.ReconnectAttempts * 2, $"重连尝试 {s.ReconnectAttempts} 次 × 2 分 = {Num(s.ReconnectAttempts * 2)} 分"));
            if (worst.LatencyPenalty > 0)
                parts.Add(("采集周期超出轮询间隔", worst.LatencyPenalty,
                    $"最近采集周期 {Num2(s.LastCycleMs)} ms 超过轮询间隔 {worst.Device.PollIntervalMs} ms，惩罚 {Num2(worst.LatencyPenalty)} 分"));
            if (!string.IsNullOrWhiteSpace(s.Error))
                parts.Add(("采集器错误", 5, $"采集器返回错误「{s.Error}」，错误归因 {s.ErrorCause}，扣分 5"));

            foreach (var p in parts.OrderByDescending(x => x.Contribution).ThenBy(x => x.Name, StringComparer.Ordinal).Take(5))
                b.Cause(p.Name, $"{p.Detail}；占 {worst.Device.Name} 通信质量扣分 {Num(worst.Score)} 分中的 {Num(p.Contribution)} 分。" +
                                 "评分规则：离线 10000 + 通信失败×10 + 超时×5 + 重连×2 + 周期超时惩罚(0~100) + 有错误文本 5。",
                    "medium", [worstEv], "来自采集器当前状态快照的量化排序，用于定位排查顺序，不等同于已确认根因。");
        }

        b.Confirm("确认累计计数是否受采集器重启影响", "通信失败、超时、重连次数为采集器运行以来的累计值，采集器重启后会清零；请结合持续观察或历史报警判断。", [worstEv], "/devices");
        if (evaluated.Count > 1)
            b.Confirm("核对设备间对比是否公平", "不同设备的协议、轮询周期与所在通道不同，评分用于同一时刻的相对比较；请结合设备重要度与通道共享情况确认。",
                evaluated.Take(Math.Min(top, 2)).Select(x => scoreEv[x.Device.Id]).ToArray(), "/devices");

        b.Step($"查看 {worst.Device.Name} 的采集器状态与错误信息", "确认在线状态、错误归因、最近轮询时间与采集周期", [worstEv], worst.Device.Name);
        b.Step($"检查 {worst.Device.Name} 的通信链路（网络/串口、网关或通道配置）", "排除物理链路、IP/端口、站号、超时设置或网关负载问题", [worstEv], worst.Device.Name);
        b.Step("检查同一网关/通道上的其他设备是否同时异常", "区分单设备故障与共享通道/网关问题", evaluated.Take(Math.Min(top, 3)).Select(x => scoreEv[x.Device.Id]).ToArray(), worst.Device.Name);
        b.Step("持续观察或结合历史报警确认通信质量是否持续恶化", "当前为瞬时快照，需确认问题是偶发还是持续", [worstEv], worst.Device.Name);

        b.Link("设备状态", "/devices", "/api/collector/status");
        b.Link("设备列表", "/devices", "/api/devices");

        var summary = worst.Score <= 0
            ? $"当前快照中 {evaluated.Count} 台有状态快照的启用设备通信质量评分均为 0（正常），未发现通信质量差的设备。"
            : $"当前采集器状态快照中，{worst.Device.Name} 通信质量最差（{Num(worst.Score)} 分，{worstOnlineText}，通信失败 {worst.Status.CommFailures} 次、超时 {worst.Status.TimeoutCount} 次、重连 {worst.Status.ReconnectAttempts} 次、最近周期 {Num2(worst.Status.LastCycleMs)} ms / 轮询 {worst.Device.PollIntervalMs} ms）；数字可在证据 {worstEv} 中核对。" +
              (missing.Count > 0 ? $"另有 {missing.Count} 台启用设备缺少状态快照，未参与排名。" : "");
        var verdict = missing.Count > 0 || worstStale ? "partial" : "answered";
        return AiFaultDiagnosisResult.Ok(b.Build(verdict, true, summary, basis));
    }
}