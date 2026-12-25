// 由 scripts/generate-api-types.mjs 从 /openapi/v1.json 生成，请勿手改。

import type { components } from '../components'

export interface AiPaths {
    "/api/ai/alarms": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 查询报警历史
         * @description Queries alarm history over a bounded window (default last 7 days) with optional state, level, keyword and tag filters. Only alarms in the caller's areas are returned. Read-only: no acknowledgement, shelving or suppression is performed.
         */
        get: {
            parameters: {
                query?: {
                    from?: string;
                    to?: string;
                    state?: string;
                    level?: string;
                    keyword?: string;
                    tagId?: number | string;
                    offset?: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiAlarmsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/devices": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 查询设备状态列表
         * @description Lists configured devices with cached collector status (online, last poll time, cycle time, communication failures). Devices outside the caller's areas are omitted entirely. A null online value means no collector status is available, not that the device is offline.
         */
        get: {
            parameters: {
                query?: {
                    areaId?: number | string;
                    online?: boolean;
                    keyword?: string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiDevicesResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/diagnose": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 设备故障诊断助手（自然语言问法）
         * @description Routes a diagnosis question (停机/产量/报警/设备通信/参数/维护建议/自动日报) to the deterministic read-only diagnosis engine. Returns the fixed six-section structure: findings, evidence, possibleCauses (ranked), confirmations, checkSteps, dataSourcesAndTimeRange. Every cited number is backed by evidence with raw record references; insufficient data yields an explicit cannot-determine verdict. Requires read scopes (history, alarms, tags); respects caller area permissions; never writes to PLC.
         */
        get: AiOperations["aiFaultDiagnoseAsk"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/diagnose/{kind}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 设备故障诊断（按场景）
         * @description Deterministic, read-only equipment fault diagnosis. kind = downtime | output | alarm | device | parameter | maintenance | daily-report. Common params: lineId, areaId, line (keyword), from, to, date(yyyy-MM-dd), top, format(json|text). output: shift/compareShift or shiftId/compareShiftId with date, or from/to + compareFrom/compareTo. alarm: deviceId. device: deviceId. parameter: tagIds (comma separated, max 10), deviceId, bucketMinutes(5..1440). maintenance: from/to + compareFrom/compareTo. daily-report: date or from/to. Fixed output structure: findings, evidence, possibleCauses, confirmations, checkSteps, dataSourcesAndTimeRange.
         */
        get: AiOperations["aiFaultDiagnose"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/field/alarm-context": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 报警发生前后 N 分钟现场上下文
         * @description Explains what happened around one alarm. Window = [start − N min, max(end, start) + N min] (default N=5, 1..30), truncated to min(now, start + N min) while the alarm is still active. Returns lifecycle/related-alarm/quality-change events as a verified sequence, history signals with quality stats, missing/bad-quality intervals from the history gap finder, alarm monitoring gaps, raw record links, and rule Cause/Action text only as check candidates. Cross-area alarm returns 403. Read-only.
         */
        get: AiOperations["aiFieldAlarmContext"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/field/shift-downtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 本班最久停机诊断
         * @description Answers “本班最久停机” for the caller's visible production lines: finds the enabled shift window containing `at` (default now), ranks confirmed downtime events clipped to [shift start, at], and returns time range, devices, raw record links, quality/gaps, a verified event sequence and check candidates (never conclusions). Unconfirmed candidates and missing reasons are listed as gaps, not fabricated. Cross-area lineId/areaId/shiftId returns 403. Read-only.
         */
        get: AiOperations["aiFieldShiftDowntime"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/field/sn-ng": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 这个 SN 为什么判 NG
         * @description Explains why a serial number was judged NG. Looks back 30 days by default (bounded by the AI max range): returns the latest Failed capture (or manual record) with field-level outcomes (value vs PassValue/FailValue), nonconforming quality inspection items with measured value vs tolerances, failed attempts and scan events as a verified timeline, explicit data gaps (no record, outcome without failed field, bad quality, simulated, partial area visibility) and check candidates. Returns 403 when records exist only outside the caller's areas. Never fabricates a root cause. Read-only.
         */
        get: AiOperations["aiFieldSnNg"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/realtime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 读取测点当前值
         * @description Reads cached current values for up to 200 tags selected by tagIds, names or deviceId. Returns quality and timestamps. Tags without a cached value are listed in missingTagIds and must not be read as zero. Never triggers device I/O.
         */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    names?: string;
                    deviceId?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiRealtimeResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/reports": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 生成统计报表
         * @description Builds a daily or monthly aggregate report (avg/min/max/count) for up to 50 tags. Returns the computed series as JSON; no file is written and nothing is emailed.
         */
        get: {
            parameters: {
                query?: {
                    type?: string;
                    from?: string;
                    to?: string;
                    tagIds?: string;
                    names?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiReportsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/tags": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 检索测点目录
         * @description Lists tags visible to the caller with name, device, unit and writability. Use this to resolve tag IDs before calling realtime, trends or reports.
         */
        get: {
            parameters: {
                query?: {
                    keyword?: string;
                    deviceId?: number | string;
                    areaId?: number | string;
                    limit?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiTagsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/tools": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 列出可供大模型调用的只读工具定义
         * @description Returns OpenAI-style function definitions for every read-only endpoint in this group. Use them directly as Function Calling tools.
         */
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/ai/trends": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /**
         * 查询历史趋势
         * @description Queries history for 1 to 10 tags over a bounded window (default 24 hours, max 31 days). Returns possibly downsampled series with Unix millisecond timestamps and a dataAsOf marker. Exceeding the history concurrency or read budget returns HTTP 429.
         */
        get: {
            parameters: {
                query?: {
                    tagIds?: string;
                    names?: string;
                    from?: string;
                    to?: string;
                    maxPoints?: number | string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["AiTrendsResponse"];
                    };
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
}

export interface AiOperations {
    aiFaultDiagnoseAsk: {
        parameters: {
            query?: {
                question?: string;
                format?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiFaultDiagnosisReport"];
                };
            };
        };
    };
    aiFaultDiagnose: {
        parameters: {
            query?: {
                question?: string;
                lineId?: number | string;
                areaId?: number | string;
                line?: string;
                from?: string;
                to?: string;
                date?: string;
                shift?: string;
                compareShift?: string;
                shiftId?: number | string;
                compareShiftId?: number | string;
                compareFrom?: string;
                compareTo?: string;
                deviceId?: number | string;
                tagIds?: string;
                top?: number | string;
                bucketMinutes?: number | string;
                format?: string;
            };
            header?: never;
            path: {
                kind: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiFaultDiagnosisReport"];
                };
            };
        };
    };
    aiFieldAlarmContext: {
        parameters: {
            query?: {
                alarmId?: number | string;
                windowMinutes?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiAlarmContextAnswer"];
                };
            };
        };
    };
    aiFieldShiftDowntime: {
        parameters: {
            query?: {
                lineId?: number | string;
                areaId?: number | string;
                shiftId?: number | string;
                at?: string;
                top?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiShiftDowntimeAnswer"];
                };
            };
        };
    };
    aiFieldSnNg: {
        parameters: {
            query?: {
                sn?: string;
                jobId?: number | string;
                from?: string;
                to?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AiSnNgAnswer"];
                };
            };
        };
    };
}
