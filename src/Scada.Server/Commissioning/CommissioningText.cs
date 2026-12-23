using System.Globalization;
using System.Text;

namespace Scada.Server.Commissioning;

/// <summary>
/// 调试助手的后端文案：检查项标题、发现说明、导入校验提示、报告文字。
/// 全部集中在此处，前端另有自己的多语言文案；接口同时返回稳定的 code 与参数，便于前端本地化。
/// </summary>
public static class CommissioningText
{
    private static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
    {
        // 大类
        ["category.io"] = "IO 检查",
        ["category.cylinder"] = "气缸检查",
        ["category.servo"] = "伺服检查",
        ["category.robot"] = "机器人检查",
        ["category.vacuum"] = "真空系统",
        ["category.sequence"] = "工序检查",
        ["category.takt"] = "节拍检查",
        ["category.alarm"] = "报警检查",
        ["category.io.desc"] = "长时间不变化、信号异常、重复绑定",
        ["category.cylinder.desc"] = "到位信号、动作耗时、到位顺序",
        ["category.servo.desc"] = "目标位置、实际位置、到位偏差",
        ["category.robot.desc"] = "启动、忙碌、完成、异常握手",
        ["category.vacuum.desc"] = "真空建立时间、压力稳定性",
        ["category.sequence.desc"] = "漏步骤、重复步骤、顺序异常",
        ["category.takt.desc"] = "超时动作、等待时间、瓶颈工站",
        ["category.alarm.desc"] = "报警触发、恢复、确认、关联测点",

        // 状态
        ["status.pending"] = "未开始",
        ["status.unverified"] = "未验证",
        ["status.passed"] = "通过",
        ["status.warning"] = "警告",
        ["status.failed"] = "失败",
        ["status.blocked"] = "无法检查",
        ["status.waived"] = "已豁免",
        ["verify.unverified"] = "未验证",
        ["verify.verified"] = "已验证",
        ["verify.manually-confirmed"] = "人工已确认",
        ["verify.unmapped"] = "未绑定测点",
        ["issue.open"] = "待处理",
        ["issue.rectified"] = "已整改待复验",
        ["issue.verified"] = "复验通过",
        ["issue.reopened"] = "复验未通过",
        ["issue.closed"] = "已关闭",
        ["result.pass"] = "通过",
        ["result.warning"] = "通过（有警告）",
        ["result.fail"] = "不通过",
        ["result.in-progress"] = "调试进行中",

        // 任务标题
        ["title.io"] = "IO 点位检查：{name}",
        ["title.cylinder.inposition"] = "到位信号：{name}",
        ["title.cylinder.duration"] = "动作耗时：{name}",
        ["title.cylinder.order"] = "到位顺序：{station}",
        ["title.servo.position"] = "位置与到位偏差：{name}",
        ["title.robot.handshake"] = "握手时序：{name}",
        ["title.vacuum.establish"] = "真空建立时间：{name}",
        ["title.vacuum.stability"] = "压力稳定性：{name}",
        ["title.sequence"] = "工序步骤：{station}",
        ["title.takt.station"] = "工站节拍：{station}",
        ["title.takt.bottleneck"] = "瓶颈工站",
        ["title.alarm"] = "报警检查：{name}",

        // 任务要求
        ["req.io"] = "只读采集点位值，记录有效变化次数；长时间不变化、信号异常或重复绑定需告警",
        ["req.cylinder.inposition"] = "开始信号后到位信号须在超时内到位，双到位信号不得同时为 1",
        ["req.cylinder.duration"] = "动作耗时（开始信号到到位信号）不得超过超时阈值",
        ["req.cylinder.order"] = "同一工站内气缸到位顺序须与动作清单的顺序号一致",
        ["req.servo.position"] = "实际位置与目标位置的偏差须在允许偏差内，并在超时内到位",
        ["req.robot.handshake"] = "启动→忙碌→完成握手须完整，异常信号须可解释",
        ["req.vacuum.establish"] = "真空建立时间不得超过上限",
        ["req.vacuum.stability"] = "保压期间压力须在允许范围内波动",
        ["req.sequence"] = "按动作清单顺序完成各工序步骤：不得漏步骤、重复步骤或顺序异常",
        ["req.takt.station"] = "工站节拍与动作耗时、动作间等待时间须满足节拍要求",
        ["req.takt.bottleneck"] = "按各工站实际节拍与要求节拍比值识别瓶颈工站",
        ["req.alarm"] = "报警须可触发、可恢复、可确认，且关联测点有效",

        // 任务摘要
        ["summary.io.waiting"] = "等待监测开始",
        ["summary.io.unverified"] = "有效变化 0 次（累计采样 {total} 条）",
        ["summary.io.verified"] = "有效变化 {changes} 次（上升 {rising} / 下降 {falling}），累计采样 {total} 条",
        ["summary.io.manually"] = "人工已确认：{note}",
        ["summary.blocked"] = "无法检查：{reason}",
        ["summary.waiting"] = "等待监测开始",
        ["summary.unverified"] = "暂未取得足够证据",
        ["summary.passed"] = "自动检查通过",
        ["summary.failed"] = "发现 {count} 项异常",
        ["summary.warning"] = "发现 {count} 项警告",
        ["summary.cylinder.inposition.passed"] = "到位信号正常（完成 {count} 次）",
        ["summary.cylinder.duration.passed"] = "动作耗时正常（最近 {last}，最大 {max}）",
        ["summary.cylinder.order.passed"] = "到位顺序正常（完成 {count} 次）",
        ["summary.servo.passed"] = "到位偏差在允许范围内（到位 {count} 次）",
        ["summary.robot.passed"] = "握手完整（完成 {count} 次，最大握手 {max}）",
        ["summary.vacuum.establish.passed"] = "真空建立正常（最长 {max}）",
        ["summary.vacuum.stability.passed"] = "压力稳定（{samples} 个样本，范围 {min} ~ {max}）",
        ["summary.sequence.passed"] = "工序完整（完成 {cycles} 轮）",
        ["summary.takt.passed"] = "节拍达标（最大 {max}，要求 {target}）",
        ["summary.alarm.passed"] = "报警触发 {triggers} 次，均已恢复并确认",
        ["cylinder.insufficient-actions"] = "工站仅 {count} 个带顺序的气缸动作，无法检查到位顺序（至少 2 个）",
        ["takt.bottleneck.none"] = "暂无工站节拍数据",

        // 发现说明
        ["io.unmapped"] = "点位未绑定测点，无法采集",
        ["io.no-data"] = "已观察 {elapsed}，未收到任何采样",
        ["io.stuck"] = "已观察 {elapsed}，有效变化 0 次（长时间不变化）",
        ["io.bad-quality"] = "坏质量样本 {bad}/{total}（占比 {ratio}）",
        ["io.signal-abnormal"] = "出现 {count} 条异常数值样本（NaN/Infinity）",
        ["io.duplicate-binding"] = "与点位 {others} 重复绑定同一测点 #{tagId}",
        ["action.missing-signal"] = "缺少必需信号：{signals}",
        ["cylinder.sensor-conflict"] = "双到位信号同时为 1（冲突 {count} 次）",
        ["cylinder.done-timeout"] = "开始信号后 {timeout} 内未收到到位信号（超时 {count} 次）",
        ["cylinder.retract-timeout"] = "复位后 {timeout} 内未收到缩回到位信号（超时 {count} 次）",
        ["cylinder.duration-timeout"] = "动作耗时最大 {max}，超过超时阈值 {timeout}",
        ["cylinder.order-violation"] = "气缸到位顺序异常：顺序 {order} 在顺序 {previous} 之前完成",
        ["servo.position-deviation"] = "到位偏差 {deviation} 超过允许偏差 {tolerance}",
        ["servo.settle-timeout"] = "移动 {timeout} 内未进入允许偏差（超时 {count} 次）",
        ["robot.missing-busy"] = "收到完成信号但未观察到忙碌信号（{count} 次）",
        ["robot.missing-done"] = "忙碌信号结束后未收到完成信号（{count} 次）",
        ["robot.fault-active"] = "异常信号触发（{count} 次）",
        ["robot.handshake-timeout"] = "握手超过 {timeout} 未完成（{count} 次）",
        ["robot.handshake-conflict"] = "忙碌与完成/异常信号同时有效（{count} 次）",
        ["vacuum.establish-timeout"] = "真空建立时间最大 {max}，超过上限 {limit}",
        ["vacuum.pressure-unstable"] = "真空压力波动 {range} 超过允许带宽 {band}（{count} 次）",
        ["vacuum.pressure-loss"] = "保压期间压力超过上限 {limit}（失去真空 {count} 次）",
        ["sequence.insufficient-steps"] = "工站仅 {count} 个带顺序的动作，无法检查工序（至少 2 个）",
        ["sequence.skipped"] = "漏步骤：{detail}",
        ["sequence.repeated"] = "重复步骤：{detail}",
        ["sequence.out-of-order"] = "顺序异常：{detail}",
        ["takt.no-requirement"] = "未导入该工站节拍要求",
        ["takt.cycle-exceeded"] = "工站节拍最大 {max}，超过要求 {target}（超限 {count} 次）",
        ["takt.action-timeout"] = "动作「{action}」耗时 {actual}，超过节拍要求 {target}",
        ["takt.wait-exceeded"] = "动作间等待最大 {max}，超过上限 {limit}（{count} 次）",
        ["takt.bottleneck"] = "瓶颈工站：{station}（实际 {cycle} / 要求 {target}，负载 {ratio}）",
        ["alarm.missing-tag"] = "报警规则关联的测点 #{tagId} 不存在",
        ["alarm.unlinked"] = "报警规则关联测点 #{tagId} 未纳入本次调试清单",
        ["alarm.not-triggered"] = "观察窗口内未触发报警",
        ["alarm.not-recovered"] = "报警持续 {elapsed} 未恢复",
        ["alarm.unacknowledged"] = "报警触发后 {elapsed} 未确认",
        ["alarm.binding-mismatch"] = "报警事件的测点与规则不一致（{count} 条）",

        // 导入与接口提示
        ["import.empty"] = "导入内容为空",
        ["import.header-missing"] = "缺少必需列：{columns}",
        ["import.row-required"] = "第 {row} 行缺少必填字段「{field}」",
        ["import.row-invalid"] = "第 {row} 行字段「{field}」无效：{reason}",
        ["import.row-duplicate"] = "第 {row} 行编号重复：{code}",
        ["import.too-many-rows"] = "导入行数超过上限（{max}）",
        ["import.unsupported"] = "不支持的导入类型：{kind}",
        ["import.bad-file"] = "无法解析导入文件：{reason}",
        ["import.invalid-cell"] = "取值不合法",
        ["import.invalid-number"] = "不是有效数字",
        ["import.invalid-signal"] = "测点不存在或不唯一",
        ["import.missing-signal"] = "未能解析信号：{signal}",
        ["import.ambiguous-tag"] = "测点名称不唯一：{signal}",
        ["import.tag-not-found"] = "测点不存在：{signal}",
        ["error.session-not-found"] = "调试会话不存在：{id}",
        ["error.session-name"] = "会话名称不能为空且不超过 80 个字符",
        ["error.task-not-found"] = "检查任务不存在：{key}",
        ["error.confirm-result"] = "人工确认结果须为 pass、fail、waive 或 clear",
        ["error.confirm-note"] = "人工确认必须填写说明",
        ["error.point-not-found"] = "点位不存在：{key}",
        ["error.tag-not-found"] = "测点不存在：{tagId}",
        ["error.issue-not-found"] = "调试问题不存在：{id}",
        ["error.issue-state"] = "当前问题状态不允许该操作：{status}",
        ["error.issue-note"] = "请填写整改说明或复验说明",
        ["error.report-not-found"] = "调试报告不存在：{id}",
        ["error.export-format"] = "导出格式须为 xlsx 或 pdf",
        ["error.phase"] = "验收阶段须为 fat 或 sat",
        ["error.acceptance-report-not-found"] = "验收报告不存在：{id}",
        ["error.acceptance-phase-mismatch"] = "验收报告阶段（{actual}）与请求阶段（{expected}）不一致",
        ["error.import-too-large"] = "导入文件过大（上限 {max} 字节）",
        ["error.invalid-base64"] = "文件内容不是有效的 Base64",
        ["error.task-not-manual"] = "该任务不支持人工确认",
        ["readiness.blocked"] = "存在 {active} 个未关闭问题、{errors} 项异常发现、{unverified} 项未验证任务，尚不满足验收关联条件",
        ["readiness.ready"] = "无未关闭问题，检查项均已有结论，可关联 FAT/SAT 验收",
        ["readiness.ready-with-warning"] = "无未关闭问题，仍有 {unverified} 项未验证任务，可关联验收但需在报告中说明",

        // 报告文字
        ["report.title"] = "设备自动调试报告",
        ["report.result.pass"] = "通过：全部检查项已验证且无未关闭问题",
        ["report.result.warning"] = "通过（有警告）：无失败项，但存在警告或未验证项",
        ["report.result.fail"] = "不通过：存在失败检查项或未关闭问题",
        ["report.result.in-progress"] = "进行中：尚未开始或尚未采集到足够数据",
        ["report.readonly"] = "第一版采用只读采集与人工确认：不向 PLC 写任何值，人工确认结论单独留痕",
        ["export.sheet.summary"] = "调试报告",
        ["export.sheet.tasks"] = "检查任务",
        ["export.sheet.points"] = "点位清单",
        ["export.sheet.issues"] = "问题清单",
        ["export.sheet.unverified"] = "未验证点位",
        ["export.page.footer"] = "只读采集 · 人工确认 · 报告指纹 {hash} · 生成于 {time}"
    };

    public static string T(string code, IReadOnlyDictionary<string, string>? args = null)
    {
        if (!Zh.TryGetValue(code, out var template)) return code;
        if (args is null || args.Count == 0) return template;
        var sb = new StringBuilder(template.Length + 16);
        for (var i = 0; i < template.Length; i++)
        {
            var ch = template[i];
            if (ch == '{')
            {
                var end = template.IndexOf('}', i + 1);
                if (end > i + 1)
                {
                    var key = template.Substring(i + 1, end - i - 1);
                    if (args.TryGetValue(key, out var value))
                    {
                        sb.Append(value);
                        i = end;
                        continue;
                    }
                }
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public static string CategoryName(string category) => T("category." + category);
    public static string CategoryDescription(string category) => T("category." + category + ".desc");
    public static string StatusText(string status) => T("status." + status);
    public static string VerificationText(string verification) => T("verify." + verification);
    public static string IssueStatusText(string status) => T("issue." + status);

    public static string Duration(long? ms)
    {
        if (ms is not long value) return "-";
        if (value < 1000) return value.ToString(CultureInfo.InvariantCulture) + " ms";
        if (value < 60_000) return (value / 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + " s";
        return (value / 60_000.0).ToString("0.##", CultureInfo.InvariantCulture) + " min";
    }

    public static string Number(double? value, string format = "0.###") =>
        value is double v && !double.IsNaN(v) && !double.IsInfinity(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "-";

    public static Dictionary<string, string> Args(params (string Key, string Value)[] pairs)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs) map[key] = value;
        return map;
    }
}