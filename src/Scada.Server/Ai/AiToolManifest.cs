namespace Scada.Server.Ai;

/// <summary>
/// 只读工具清单：把 /api/ai/* 的每个端点翻译成 OpenAI function-calling 风格的工具定义。
/// 模型拿到这份清单即可直接挂成工具，无需再手工拼 Function Calling 参数。
/// 清单内容与 AiEndpoints 一一对应：新增端点时同步补充，保持描述与实际行为一致。
/// </summary>
public static class AiToolManifest
{
    public static object Build(AiOptions options) => new
    {
        version = "v1",
        // 显式声明只读：模型据此知道这些工具不会改变现场状态，可以放心用于排障与问答。
        readOnly = true,
        baseUrl = "/api/ai",
        notes = "All endpoints are GET-only and never modify system state. Alarms, history and reports are filtered to the caller's authorized areas.",
        // 治理边界：AI 生成内容（诊断结论、建议、报表草稿）不能绕过控制审批直接改变现场。
        governance = new
        {
            tier = "analysis",
            siteBound = true,
            fieldChanged = false,
            controlApprovalRequired = true,
            aiGeneratedContentCanBypassControlApproval = false,
            approvalPath = "MCP two-step preview -> confirmToken -> ControlUser area permission -> control pipeline",
            auditReplay = "GET /api/audit/replay/{traceId}"
        },
        tools = new object[]
        {
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_list_devices",
                    description = "List SCADA devices with their collector status (online, last poll time, cycle time, communication failures). Use this to check whether a device is reachable before reading its values. Devices outside the caller's authorized areas are omitted.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["areaId"] = new { type = "integer", description = "Optional area ID to restrict the list." },
                            ["online"] = new { type = "boolean", description = "Optional filter for online (true) or offline (false) devices." },
                            ["keyword"] = new { type = "string", description = "Optional device name substring." },
                            ["limit"] = new { type = "integer", description = "Maximum devices to return, 1 to 500. Default 100." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_get_realtime",
                    description = "Read current cached values of SCADA tags, with quality and timestamps. Missing tags are returned in missingTagIds and must not be interpreted as zero. Never triggers device communication.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["tagIds"] = new { type = "string", description = "Comma-separated tag IDs, at most 200." },
                            ["names"] = new { type = "string", description = "Comma-separated tag names. Used when tag IDs are unknown." },
                            ["deviceId"] = new { type = "integer", description = "Optional device ID to read all of its tags." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_get_trends",
                    description = "Query historical trend series for 1 to 10 tags over a bounded window (default last 24 hours). Returns possibly downsampled points with Unix millisecond timestamps. Use this to analyze how a value changed over time.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["tagIds"] = new { type = "string", description = "Comma-separated tag IDs, at most 10." },
                            ["names"] = new { type = "string", description = "Comma-separated tag names." },
                            ["from"] = new { type = "string", description = "Start time as Unix milliseconds or ISO-8601. Default 24 hours before 'to'." },
                            ["to"] = new { type = "string", description = "End time as Unix milliseconds or ISO-8601. Default now." },
                            ["maxPoints"] = new { type = "integer", description = "Total point budget, 20 to 1000. Default 500." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_query_alarms",
                    description = "Query alarm history with optional state, level, keyword and tag filters. Only alarms in the caller's authorized areas are returned. Includes the rule's cause and recommended action when available. Read-only: nothing is acknowledged or shelved.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["from"] = new { type = "string", description = "Start time as Unix milliseconds or ISO-8601. Default 7 days before 'to'." },
                            ["to"] = new { type = "string", description = "End time as Unix milliseconds or ISO-8601. Default now." },
                            ["state"] = new { type = "string", description = "Alarm state filter: Unack, Acked, RtnUnack, Active, Shelved or Suppressed." },
                            ["level"] = new { type = "string", description = "Alarm level filter, for example High, Medium or Low." },
                            ["keyword"] = new { type = "string", description = "Optional keyword matched against the alarm message." },
                            ["tagId"] = new { type = "integer", description = "Optional tag ID to filter alarms." },
                            ["offset"] = new { type = "integer", description = "Number of rows to skip. Default 0." },
                            ["limit"] = new { type = "integer", description = $"Page size, 1 to {options.MaxAlarmRows}. Default 50." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_get_reports",
                    description = "Build a daily or monthly aggregate report (average, min, max, sample count) for up to 50 tags. Returns the computed series as JSON; no file is written and nothing is sent out.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["type"] = new { type = "string", description = "Report granularity: 'daily' or 'monthly'. Default 'daily'." },
                            ["from"] = new { type = "string", description = "Start time as Unix milliseconds or ISO-8601." },
                            ["to"] = new { type = "string", description = "End time as Unix milliseconds or ISO-8601." },
                            ["tagIds"] = new { type = "string", description = "Comma-separated tag IDs, at most 50." },
                            ["names"] = new { type = "string", description = "Comma-separated tag names." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_list_tags",
                    description = "List SCADA tags visible to the caller, with name, device, unit and writability. Use this first to resolve tag IDs and units before reading values, trends or reports.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["keyword"] = new { type = "string", description = "Optional name or description substring." },
                            ["deviceId"] = new { type = "integer", description = "Optional device ID to restrict the list." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["limit"] = new { type = "integer", description = "Maximum tags to return, 1 to 500. Default 100." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_shift_longest_downtime",
                    description = "Answer “本班最久停机” (longest downtime this shift) for visible production lines. Uses the enabled shift containing 'at' (default now) and ranks confirmed downtime events clipped to [shift start, at]. Returns timeRange, devices, raw record links (uiPath/apiPath), quality, gaps (no shift configured, unconfirmed events, missing reason), verifiedSequence (facts with record IDs) and checkCandidates (causes to verify, not conclusions). Cross-area lineId/areaId/shiftId returns 403. Read-only; never triggers control.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["lineId"] = new { type = "integer", description = "Optional production line ID. Must be inside the caller's areas." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID to restrict visible lines." },
                            ["shiftId"] = new { type = "integer", description = "Optional explicit shift definition ID (must be enabled and visible)." },
                            ["at"] = new { type = "string", description = "Reference time as Unix milliseconds or ISO-8601. Default now. The shift containing this time is treated as the current shift." },
                            ["top"] = new { type = "integer", description = "How many longest events to list, 1 to 20. Default 5." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_alarm_context",
                    description = "Answer “这次报警发生前后五分钟” for one alarm: returns the window [start − N min, max(end, start) + N min] (default N=5), the alarm and related alarms, tag history signals with quality stats, missing/bad-quality intervals, alarm monitoring gaps, a verified event sequence (alarm raise/ack/recover, related alarms, quality changes) and checkCandidates (rule Cause/Action only as unverified configuration text). Cross-area alarm returns 403.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["alarmId"] = new { type = "integer", description = "Alarm event ID to inspect." },
                            ["windowMinutes"] = new { type = "integer", description = "Minutes before/after the alarm occurrence, 1 to 30. Default 5." }
                        },
                        required = new[] { "alarmId" },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_sn_ng",
                    description = "Answer “这个 SN 为什么判 NG”: finds the latest Failed traceability capture (or manual record) and nonconforming quality inspection for a serial number within the last 30 days (bounded by max range). Returns field-level outcomes (value vs PassValue/FailValue), nonconforming inspection items (measured value vs tolerances), failed attempts/scan events, data gaps (no record, Failed without failed field, bad quality, simulated, partial area visibility), raw record links and checkCandidates. Never fabricates a root cause. Cross-area SN returns 403.",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["sn"] = new { type = "string", description = "Serial number to explain." },
                            ["jobId"] = new { type = "integer", description = "Optional traceability job ID to narrow the records." },
                            ["from"] = new { type = "string", description = "Start time as Unix milliseconds or ISO-8601. Default 30 days before 'to'." },
                            ["to"] = new { type = "string", description = "End time as Unix milliseconds or ISO-8601. Default now." }
                        },
                        required = new[] { "sn" },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_fault",
                    description = "设备故障诊断助手自然语言入口（GET /api/ai/diagnose）：确定性路由“停机/产量/报警/通信/参数/维护建议/日报”七类问题，返回固定六段结构（发现的问题、相关数据证据、可能原因及排序、需要进一步确认的事项、建议检查步骤、数据来源与查询时间范围）。所有数字可追溯到原始记录，数据不足时明确返回无法判断。只读，尊重调用者区域权限，不写 PLC。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["question"] = new { type = "string", description = "Natural-language diagnosis question, e.g. 为什么今天3号工站频繁停机？" },
                            ["format"] = new { type = "string", description = "json (default) or text (fixed six-section plain text)." }
                        },
                        required = new[] { "question" },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_downtime",
                    description = "停机分析（GET /api/ai/diagnose/downtime）：按可见产线统计窗口内已确认停机次数、时长、最长单次与原因排名，引用 DowntimeEvents 原始记录；未确认/缺原因显式列为缺口；仅有未确认事件时返回数据不足。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["lineId"] = new { type = "integer", description = "Optional production line ID." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["line"] = new { type = "string", description = "Optional line name keyword, e.g. 3号工站." },
                            ["from"] = new { type = "string", description = "Start time as Unix ms or ISO-8601." },
                            ["to"] = new { type = "string", description = "End time as Unix ms or ISO-8601." },
                            ["date"] = new { type = "string", description = "Local date yyyy-MM-dd." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_output",
                    description = "产量分析（GET /api/ai/diagnose/output）：按班次（date + shift/compareShift 或 shiftId/compareShiftId）或自定义时段对比 OEE 良品/不良/报废产量差，拆解时间与质量构成并按理想节拍折算影响排序，引用产量修正/停机/预聚合原始记录。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["lineId"] = new { type = "integer", description = "Optional production line ID." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["date"] = new { type = "string", description = "Local date yyyy-MM-dd for shift comparison." },
                            ["shift"] = new { type = "string", description = "Current shift name, e.g. 夜班." },
                            ["compareShift"] = new { type = "string", description = "Baseline shift name, e.g. 白班." },
                            ["shiftId"] = new { type = "integer", description = "Optional explicit current shift ID." },
                            ["compareShiftId"] = new { type = "integer", description = "Optional explicit baseline shift ID." },
                            ["from"] = new { type = "string", description = "Custom period start (Unix ms or ISO-8601)." },
                            ["to"] = new { type = "string", description = "Custom period end." },
                            ["compareFrom"] = new { type = "string", description = "Custom baseline start." },
                            ["compareTo"] = new { type = "string", description = "Custom baseline end." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_alarms",
                    description = "报警分析（GET /api/ai/diagnose/alarm）：按可见区域统计非仿真报警并按规则/消息分组排名，报告抑制/暂挂/抖动与仿真数量，规则 Cause/Action 仅作未验证参考；无正式报警返回数据不足。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["deviceId"] = new { type = "integer", description = "Optional device ID." },
                            ["from"] = new { type = "string", description = "Start time as Unix ms or ISO-8601. Default 7 days before to." },
                            ["to"] = new { type = "string", description = "End time." },
                            ["date"] = new { type = "string", description = "Local date yyyy-MM-dd." },
                            ["top"] = new { type = "integer", description = "Ranking size 1..50. Default 10." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_device_communication",
                    description = "设备通信质量分析（GET /api/ai/diagnose/device）：读取 ICollectorControl 当前状态快照，按确定性扣分规则（离线10000 + 通信失败×10 + 超时×5 + 重连×2 + 周期超时惩罚0~100 + 错误文本5）找最差设备并给出扣分构成；采集器不可用时返回数据不足且不影响采集本身。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["deviceId"] = new { type = "integer", description = "Optional single device ID." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["top"] = new { type = "integer", description = "Ranking size 1..20. Default 5." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_diagnose_parameter_correlation",
                    description = "参数相关性分析（GET /api/ai/diagnose/parameter）：按等宽时间桶计算质检不良率与 Good 非仿真历史样本桶均值的 Pearson 相关系数（至少 6 个配对桶，范围 ≤31 天，桶数 ≤400）。相关性仅表示统计关联不代表因果；样本不足或序列恒定返回数据不足。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["tagIds"] = new { type = "string", description = "Comma-separated numeric tag IDs, at most 10." },
                            ["deviceId"] = new { type = "integer", description = "Optional device ID filter." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID filter." },
                            ["from"] = new { type = "string", description = "Start time. Default 7 days before to." },
                            ["to"] = new { type = "string", description = "End time." },
                            ["bucketMinutes"] = new { type = "integer", description = "Bucket width 5..1440 minutes. Default 60." },
                            ["top"] = new { type = "integer", description = "Ranking size 1..10. Default 5." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_suggest_maintenance",
                    description = "维护建议（GET /api/ai/diagnose/maintenance）：近期与等长上期对比可见产线确认故障停机次数与设备非仿真报警次数，找出故障频率正在上升的设备/产线并给出排查优先级；无事件返回数据不足。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["lineId"] = new { type = "integer", description = "Optional production line ID." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["from"] = new { type = "string", description = "Recent period start. Default 7 days before to." },
                            ["to"] = new { type = "string", description = "Recent period end." },
                            ["compareFrom"] = new { type = "string", description = "Baseline period start. Default equal-length period before from." },
                            ["compareTo"] = new { type = "string", description = "Baseline period end." },
                            ["top"] = new { type = "integer", description = "Ranking size 1..20. Default 5." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "scada_generate_daily_report",
                    description = "自动日报（GET /api/ai/diagnose/daily-report）：默认昨天本地日界，汇总可见产线 OEE KPI、已确认/未确认停机、非仿真报警与质检不良率；固定六段输出，引用原始记录与复算接口；无数据明确返回数据不足无法判断。只读。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["date"] = new { type = "string", description = "Local date yyyy-MM-dd. Default yesterday." },
                            ["from"] = new { type = "string", description = "Optional custom start." },
                            ["to"] = new { type = "string", description = "Optional custom end." },
                            ["areaId"] = new { type = "integer", description = "Optional area ID." },
                            ["lineId"] = new { type = "integer", description = "Optional production line ID." },
                            ["format"] = new { type = "string", description = "json (default) or text." }
                        },
                        additionalProperties = false
                    }
                }
            }
        }
    };
}
