using System.Globalization;

namespace Scada.Server.Commissioning;

/// <summary>按导入的清单生成 8 大类检查任务（纯函数，不触碰设备）。</summary>
public static class CommissioningTaskBuilder
{
    public static List<CommissioningTaskRecord> Build(CommissioningSessionDocument doc)
    {
        var tasks = new List<CommissioningTaskRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(CommissioningTaskRecord task)
        {
            if (seen.Add(task.Key)) tasks.Add(task);
        }

        foreach (var point in doc.Points.OrderBy(p => p.Source, StringComparer.Ordinal).ThenBy(p => p.Code, StringComparer.Ordinal))
        {
            var display = string.IsNullOrWhiteSpace(point.Name) || point.Name == point.Code ? point.Code : $"{point.Code} {point.Name}";
            Add(new CommissioningTaskRecord
            {
                Key = $"io:{point.Key}",
                Category = CommissioningCategories.Io,
                Title = CommissioningText.T("title.io", CommissioningText.Args(("name", display))),
                TargetType = "point",
                TargetId = point.Key,
                TargetName = display,
                Requirement = CommissioningText.T("req.io")
            });
        }

        var stations = new List<string>();
        foreach (var action in doc.Actions.OrderBy(a => a.Station, StringComparer.Ordinal).ThenBy(a => a.Order).ThenBy(a => a.Key, StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(action.Station) && !stations.Contains(action.Station, StringComparer.Ordinal)) stations.Add(action.Station);
            switch (action.Kind)
            {
                case CommissioningActionKinds.Cylinder:
                    Add(new CommissioningTaskRecord
                    {
                        Key = $"cylinder:inposition:{action.Key}", Category = CommissioningCategories.Cylinder,
                        Title = CommissioningText.T("title.cylinder.inposition", CommissioningText.Args(("name", action.Name))),
                        TargetType = "action", TargetId = action.Key, TargetName = action.Name,
                        Requirement = CommissioningText.T("req.cylinder.inposition")
                    });
                    Add(new CommissioningTaskRecord
                    {
                        Key = $"cylinder:duration:{action.Key}", Category = CommissioningCategories.Cylinder,
                        Title = CommissioningText.T("title.cylinder.duration", CommissioningText.Args(("name", action.Name))),
                        TargetType = "action", TargetId = action.Key, TargetName = action.Name,
                        Requirement = CommissioningText.T("req.cylinder.duration")
                    });
                    break;
                case CommissioningActionKinds.Servo:
                    Add(new CommissioningTaskRecord
                    {
                        Key = $"servo:position:{action.Key}", Category = CommissioningCategories.Servo,
                        Title = CommissioningText.T("title.servo.position", CommissioningText.Args(("name", action.Name))),
                        TargetType = "action", TargetId = action.Key, TargetName = action.Name,
                        Requirement = CommissioningText.T("req.servo.position")
                    });
                    break;
                case CommissioningActionKinds.Robot:
                    Add(new CommissioningTaskRecord
                    {
                        Key = $"robot:handshake:{action.Key}", Category = CommissioningCategories.Robot,
                        Title = CommissioningText.T("title.robot.handshake", CommissioningText.Args(("name", action.Name))),
                        TargetType = "action", TargetId = action.Key, TargetName = action.Name,
                        Requirement = CommissioningText.T("req.robot.handshake")
                    });
                    break;
                case CommissioningActionKinds.Vacuum:
                    Add(new CommissioningTaskRecord
                    {
                        Key = $"vacuum:establish:{action.Key}", Category = CommissioningCategories.Vacuum,
                        Title = CommissioningText.T("title.vacuum.establish", CommissioningText.Args(("name", action.Name))),
                        TargetType = "action", TargetId = action.Key, TargetName = action.Name,
                        Requirement = CommissioningText.T("req.vacuum.establish")
                    });
                    Add(new CommissioningTaskRecord
                    {
                        Key = $"vacuum:stability:{action.Key}", Category = CommissioningCategories.Vacuum,
                        Title = CommissioningText.T("title.vacuum.stability", CommissioningText.Args(("name", action.Name))),
                        TargetType = "action", TargetId = action.Key, TargetName = action.Name,
                        Requirement = CommissioningText.T("req.vacuum.stability")
                    });
                    break;
            }
        }

        foreach (var station in stations)
        {
            var cylinders = doc.Actions.Where(a => string.Equals(a.Station, station, StringComparison.Ordinal) &&
                                                   a.Kind == CommissioningActionKinds.Cylinder && a.Order > 0).ToList();
            if (cylinders.Count >= 2)
            {
                Add(new CommissioningTaskRecord
                {
                    Key = $"cylinder:order:{station}", Category = CommissioningCategories.Cylinder,
                    Title = CommissioningText.T("title.cylinder.order", CommissioningText.Args(("station", station))),
                    TargetType = "station", TargetId = station, TargetName = station,
                    Requirement = CommissioningText.T("req.cylinder.order")
                });
            }
            if (CommissioningObservation.OrderedActions(doc, station).Count >= 2)
            {
                Add(new CommissioningTaskRecord
                {
                    Key = $"sequence:{station}", Category = CommissioningCategories.Sequence,
                    Title = CommissioningText.T("title.sequence", CommissioningText.Args(("station", station))),
                    TargetType = "station", TargetId = station, TargetName = station,
                    Requirement = CommissioningText.T("req.sequence")
                });
            }
        }

        foreach (var station in doc.Stations.Where(s => s.TaktTargetMs > 0).OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            Add(new CommissioningTaskRecord
            {
                Key = $"takt:station:{station.Name}", Category = CommissioningCategories.Takt,
                Title = CommissioningText.T("title.takt.station", CommissioningText.Args(("station", station.Name))),
                TargetType = "station", TargetId = station.Name, TargetName = station.Name,
                Requirement = CommissioningText.T("req.takt.station")
            });
        }
        if (doc.Stations.Any(s => s.TaktTargetMs > 0))
        {
            Add(new CommissioningTaskRecord
            {
                Key = "takt:bottleneck", Category = CommissioningCategories.Takt,
                Title = CommissioningText.T("title.takt.bottleneck"),
                TargetType = "system", TargetId = "bottleneck", TargetName = CommissioningText.T("title.takt.bottleneck"),
                Requirement = CommissioningText.T("req.takt.bottleneck")
            });
        }
        return tasks;
    }

    /// <summary>用新定义合并旧任务：同 Key 的保留人工确认、复验重置时间与发现历史。</summary>
    public static void MergeInto(CommissioningSessionDocument doc)
    {
        var fresh = Build(doc);
        var old = doc.Tasks.ToDictionary(t => t.Key, StringComparer.Ordinal);
        foreach (var task in fresh)
        {
            if (!old.TryGetValue(task.Key, out var prev)) continue;
            task.Manual = prev.Manual;
            task.EvidenceSinceTs = prev.EvidenceSinceTs;
            task.Findings = prev.Findings;
            task.AutoStatus = prev.AutoStatus;
            task.Status = prev.Status;
            task.AutoSummary = prev.AutoSummary;
            task.Metrics = prev.Metrics;
            task.Details = prev.Details;
            task.LastEvaluatedTs = prev.LastEvaluatedTs;
        }
        doc.Tasks = fresh;
    }
}

/// <summary>
/// 八类检查的纯分析器：给定会话文档、报警快照与当前时刻，重算每个任务的自动结论、发现与问题清单。
/// 只读语义：不修改任何测点/设备配置，不产生写 PLC 的请求。
/// </summary>
public static class CommissioningEvaluator
{
    private sealed record FindingDraft(string Code, string Severity, Dictionary<string, string> Args);

    private sealed class TaskDraft
    {
        public string AutoStatus { get; set; } = CommissioningTaskStatus.Pending;
        public string Summary { get; set; } = "";
        public Dictionary<string, double> Metrics { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Details { get; } = new(StringComparer.Ordinal);
        public List<FindingDraft> Findings { get; } = [];
        public void Add(string code, string severity, params (string Key, string Value)[] args) =>
            Findings.Add(new FindingDraft(code, severity, args.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal)));
        public bool HasError => Findings.Any(f => f.Severity == CommissioningSeverity.Error);
        public bool HasWarning => Findings.Any(f => f.Severity == CommissioningSeverity.Warning);
        public int Count(string severity) => Findings.Count(f => f.Severity == severity);
    }

    private sealed class EvalContext
    {
        public required CommissioningSessionDocument Doc { get; init; }
        public CommissioningAlarmSnapshot? Alarms { get; init; }
        public long Now { get; init; }
        /// <summary>是否已有监测证据窗口（开始过监测；停止监测后保留已采集的证据与结论）。</summary>
        public bool Monitoring { get; init; }
        /// <summary>当前是否正在监测（只有正在监测时才产生“无采样/迟到/未触发”等时间相关发现）。</summary>
        public bool Active { get; init; }
        public long ElapsedMs { get; init; }
        public Dictionary<int, List<string>> DuplicateTags { get; init; } = new();
    }

    public static void Evaluate(CommissioningSessionDocument doc, CommissioningAlarmSnapshot? alarms, long now)
    {
        doc.Thresholds.Normalize();
        CommissioningObservation.AdvanceTime(doc, now);
        EnsureAlarmTasks(doc, alarms);
        var active = doc.Status == "monitoring" && doc.MonitoringStartedTs is not null;
        var hasEvidence = doc.MonitoringStartedTs is not null;
        var elapsedEnd = active ? now : doc.MonitoringStoppedTs ?? now;
        var ctx = new EvalContext
        {
            Doc = doc,
            Alarms = alarms,
            Now = now,
            Monitoring = hasEvidence,
            Active = active,
            ElapsedMs = hasEvidence ? Math.Max(0, elapsedEnd - doc.MonitoringStartedTs!.Value) : 0,
            DuplicateTags = doc.Points.Where(p => p.TagId is not null && p.MappingStatus == "mapped")
                .GroupBy(p => p.TagId!.Value)
                .Where(g => g.Count() > 1)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Key).ToList())
        };

        foreach (var task in doc.Tasks)
        {
            var draft = task.Category switch
            {
                CommissioningCategories.Io => EvalIo(ctx, task),
                CommissioningCategories.Cylinder => EvalCylinder(ctx, task),
                CommissioningCategories.Servo => EvalServo(ctx, task),
                CommissioningCategories.Robot => EvalRobot(ctx, task),
                CommissioningCategories.Vacuum => EvalVacuum(ctx, task),
                CommissioningCategories.Sequence => EvalSequence(ctx, task),
                CommissioningCategories.Takt => EvalTakt(ctx, task),
                CommissioningCategories.Alarm => EvalAlarm(ctx, task),
                _ => null
            };
            if (draft is null) continue;
            ApplyDraft(task, draft, now);
        }

        FinalizePoints(doc);
        SyncIssues(doc, now);
        doc.LastEvaluatedTs = now;
    }

    public static string EffectiveStatus(CommissioningTaskRecord task)
    {
        if (task.Manual is null) return task.AutoStatus;
        return task.Manual.Result switch
        {
            "pass" => CommissioningTaskStatus.Passed,
            "fail" => CommissioningTaskStatus.Failed,
            "waive" => CommissioningTaskStatus.Waived,
            _ => task.AutoStatus
        };
    }

    private static void ApplyDraft(CommissioningTaskRecord task, TaskDraft draft, long now)
    {
        var previous = task.Findings.ToDictionary(f => f.Code, StringComparer.Ordinal);
        var merged = new List<CommissioningFindingRecord>();
        foreach (var f in draft.Findings)
        {
            var message = CommissioningText.T(f.Code, f.Args);
            if (previous.TryGetValue(f.Code, out var prev) && prev.Message == message)
            {
                prev.LastTs = now;
                prev.SeenCount++;
                prev.Severity = f.Severity;
                merged.Add(prev);
            }
            else
            {
                merged.Add(new CommissioningFindingRecord
                {
                    Code = f.Code,
                    Severity = f.Severity,
                    Message = message,
                    Params = new Dictionary<string, string>(f.Args, StringComparer.Ordinal),
                    FirstTs = now,
                    LastTs = now,
                    SeenCount = 1
                });
            }
        }
        task.Findings = merged;
        task.Metrics = new Dictionary<string, double>(draft.Metrics, StringComparer.Ordinal);
        task.Details = new Dictionary<string, string>(draft.Details, StringComparer.Ordinal);
        task.AutoStatus = draft.AutoStatus;
        task.AutoSummary = draft.Summary;
        task.Status = EffectiveStatus(task);
        task.LastEvaluatedTs = now;
    }

    private static void FinalizePoints(CommissioningSessionDocument doc)
    {
        var pointTasks = doc.Tasks.Where(t => t.Category == CommissioningCategories.Io)
            .ToDictionary(t => t.TargetId, StringComparer.Ordinal);
        foreach (var point in doc.Points)
        {
            if (point.TagId is null || point.MappingStatus != "mapped")
            {
                point.Verification = CommissioningPointVerification.Unmapped;
                continue;
            }
            if (point.ValidChangeCount >= doc.Thresholds.MinValidChanges)
            {
                point.Verification = CommissioningPointVerification.Verified;
                continue;
            }
            var manual = pointTasks.TryGetValue(point.Key, out var task) ? task.Manual : null;
            point.Verification = manual?.Result == "pass"
                ? CommissioningPointVerification.ManuallyConfirmed
                : CommissioningPointVerification.Unverified;
        }
    }

    // ---------------------------------------------------------------------
    // IO 检查
    // ---------------------------------------------------------------------

    private static TaskDraft EvalIo(EvalContext ctx, CommissioningTaskRecord task)
    {
        var t = ctx.Doc.Thresholds;
        var point = ctx.Doc.Points.FirstOrDefault(p => p.Key == task.TargetId);
        var draft = new TaskDraft();
        if (point is null)
        {
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", task.TargetName)));
            return draft;
        }

        draft.Metrics["totalSamples"] = point.TotalSamples;
        draft.Metrics["validChangeCount"] = point.ValidChangeCount;
        draft.Metrics["risingCount"] = point.RisingCount;
        draft.Metrics["fallingCount"] = point.FallingCount;
        draft.Metrics["badQualitySamples"] = point.BadQualitySamples;
        draft.Metrics["simulatedSamples"] = point.SimulatedSamples;
        draft.Metrics["abnormalSamples"] = point.AbnormalSamples;
        draft.Metrics["outOfOrderSamples"] = point.OutOfOrderSamples;
        draft.Metrics["observedMs"] = ctx.ElapsedMs;
        draft.Details["direction"] = point.Direction;
        draft.Details["signalType"] = point.SignalType;
        if (point.TagId is int tagId) draft.Metrics["tagId"] = tagId;
        if (point.LastValue is double last) draft.Details["lastValue"] = last.ToString("0.###", CultureInfo.InvariantCulture);
        else if (point.LastText is not null) draft.Details["lastValue"] = point.LastText;
        if (point.LastQuality is not null) draft.Details["lastQuality"] = point.LastQuality;

        if (point.TagId is null || point.MappingStatus != "mapped")
        {
            draft.Add("io.unmapped", CommissioningSeverity.Warning, ("name", point.Name));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("io.unmapped"))));
            return draft;
        }

        if (ctx.DuplicateTags.TryGetValue(point.TagId.Value, out var others))
        {
            var otherKeys = others.Where(k => k != point.Key).ToList();
            if (otherKeys.Count > 0)
                draft.Add("io.duplicate-binding", CommissioningSeverity.Error, ("others", string.Join("、", otherKeys)), ("tagId", point.TagId.Value.ToString(CultureInfo.InvariantCulture)));
        }
        if (ctx.Active)
        {
            if (point.TotalSamples == 0 && ctx.ElapsedMs >= t.NoDataAfterMs)
                draft.Add("io.no-data", CommissioningSeverity.Error, ("elapsed", CommissioningText.Duration(ctx.ElapsedMs)));
            if (point.ValidChangeCount == 0 && ctx.ElapsedMs >= t.StuckAfterMs)
                draft.Add("io.stuck", CommissioningSeverity.Warning, ("elapsed", CommissioningText.Duration(ctx.ElapsedMs)));
        }
        if (point.BadQualitySamples >= t.BadQualityMinSamples && point.TotalSamples > 0 &&
            point.BadQualitySamples / (double)point.TotalSamples >= t.BadQualityRatio)
        {
            var ratio = point.BadQualitySamples / (double)point.TotalSamples;
            draft.Add("io.bad-quality", CommissioningSeverity.Error,
                ("bad", point.BadQualitySamples.ToString(CultureInfo.InvariantCulture)),
                ("total", point.TotalSamples.ToString(CultureInfo.InvariantCulture)),
                ("ratio", ratio.ToString("P0", CultureInfo.InvariantCulture)));
        }
        if (point.AbnormalSamples > 0)
            draft.Add("io.signal-abnormal", CommissioningSeverity.Error, ("count", point.AbnormalSamples.ToString(CultureInfo.InvariantCulture)));

        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (draft.HasWarning) draft.AutoStatus = CommissioningTaskStatus.Warning;
        else if (!ctx.Monitoring) draft.AutoStatus = CommissioningTaskStatus.Pending;
        else if (point.ValidChangeCount >= t.MinValidChanges) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = CommissioningTaskStatus.Unverified;

        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Pending => CommissioningText.T("summary.io.waiting"),
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.io.verified",
                CommissioningText.Args(("changes", point.ValidChangeCount.ToString(CultureInfo.InvariantCulture)),
                    ("rising", point.RisingCount.ToString(CultureInfo.InvariantCulture)),
                    ("falling", point.FallingCount.ToString(CultureInfo.InvariantCulture)),
                    ("total", point.TotalSamples.ToString(CultureInfo.InvariantCulture)))),
            _ when draft.Findings.Count > 0 => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T("summary.io.unverified", CommissioningText.Args(("total", point.TotalSamples.ToString(CultureInfo.InvariantCulture))))
        };
        return draft;
    }

    // ---------------------------------------------------------------------
    // 气缸检查
    // ---------------------------------------------------------------------

    private static TaskDraft EvalCylinder(EvalContext ctx, CommissioningTaskRecord task)
    {
        if (task.Key.StartsWith("cylinder:order:", StringComparison.Ordinal)) return EvalCylinderOrder(ctx, task);
        var draft = new TaskDraft();
        var action = ctx.Doc.Actions.FirstOrDefault(a => a.Key == task.TargetId);
        if (action is null)
        {
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", task.TargetName)));
            return draft;
        }
        var state = ctx.Doc.Runtime.Actions.GetValueOrDefault(action.Key) ?? new CommissioningActionState();
        var missing = new List<string>();
        if (action.StartTagId is null) missing.Add("开始信号");
        if (task.Key.StartsWith("cylinder:inposition:", StringComparison.Ordinal))
        {
            if (action.DoneTagId is null && action.Done2TagId is null) missing.Add("到位信号");
        }
        else if (action.DoneTagId is null) missing.Add("到位信号");
        if (action.UnresolvedSignals.Count > 0) missing.AddRange(action.UnresolvedSignals.Select(s => $"未解析信号 {s}"));
        if (missing.Count > 0)
        {
            draft.Add("action.missing-signal", CommissioningSeverity.Warning, ("signals", string.Join("、", missing)));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("action.missing-signal", CommissioningText.Args(("signals", string.Join("、", missing)))))));
            return draft;
        }

        if (task.Key.StartsWith("cylinder:inposition:", StringComparison.Ordinal))
        {
            draft.Metrics["completionCount"] = state.CompletionCount;
            draft.Metrics["doneTimeoutCount"] = state.DoneTimeoutCount;
            draft.Metrics["retractTimeoutCount"] = state.RetractTimeoutCount;
            draft.Metrics["sensorConflictCount"] = state.SensorConflictCount;
            draft.Metrics["timeoutMs"] = action.TimeoutMs;
            if (state.SensorConflictCount > 0)
                draft.Add("cylinder.sensor-conflict", CommissioningSeverity.Error, ("count", state.SensorConflictCount.ToString(CultureInfo.InvariantCulture)));
            if (state.DoneTimeoutCount > 0)
                draft.Add("cylinder.done-timeout", CommissioningSeverity.Error,
                    ("timeout", CommissioningText.Duration(action.TimeoutMs)), ("count", state.DoneTimeoutCount.ToString(CultureInfo.InvariantCulture)));
            if (state.RetractTimeoutCount > 0)
                draft.Add("cylinder.retract-timeout", CommissioningSeverity.Error,
                    ("timeout", CommissioningText.Duration(action.TimeoutMs)), ("count", state.RetractTimeoutCount.ToString(CultureInfo.InvariantCulture)));
            if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
            else if (state.CompletionCount > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
            else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
            draft.Summary = draft.AutoStatus switch
            {
                CommissioningTaskStatus.Passed => CommissioningText.T("summary.cylinder.inposition.passed", CommissioningText.Args(("count", state.CompletionCount.ToString(CultureInfo.InvariantCulture)))),
                CommissioningTaskStatus.Failed => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
                _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
            };
            return draft;
        }

        // 动作耗时
        draft.Metrics["completionCount"] = state.CompletionCount;
        draft.Metrics["timeoutMs"] = action.TimeoutMs;
        if (state.LastDurationMs is long last) draft.Metrics["lastDurationMs"] = last;
        if (state.MaxDurationMs is long max) draft.Metrics["maxDurationMs"] = max;
        if (state.CompletionCount > 0) draft.Metrics["avgDurationMs"] = state.DurationSumMs / state.CompletionCount;
        if (state.MaxDurationMs is long maxDuration && maxDuration > action.TimeoutMs)
            draft.Add("cylinder.duration-timeout", CommissioningSeverity.Error,
                ("max", CommissioningText.Duration(maxDuration)), ("timeout", CommissioningText.Duration(action.TimeoutMs)));
        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (state.CompletionCount > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.cylinder.duration.passed", CommissioningText.Args(
                ("last", CommissioningText.Duration(state.LastDurationMs)), ("max", CommissioningText.Duration(state.MaxDurationMs)))),
            CommissioningTaskStatus.Failed => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    private static TaskDraft EvalCylinderOrder(EvalContext ctx, CommissioningTaskRecord task)
    {
        var draft = new TaskDraft();
        var station = task.TargetId;
        var cylinders = ctx.Doc.Actions.Where(a => string.Equals(a.Station, station, StringComparison.Ordinal) &&
                                                   a.Kind == CommissioningActionKinds.Cylinder && a.Order > 0).ToList();
        if (cylinders.Count < 2)
        {
            draft.Add("cylinder.insufficient-actions", CommissioningSeverity.Warning, ("count", cylinders.Count.ToString(CultureInfo.InvariantCulture)));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("cylinder.insufficient-actions", CommissioningText.Args(("count", cylinders.Count.ToString(CultureInfo.InvariantCulture)))))));
            return draft;
        }
        var state = ctx.Doc.Runtime.Stations.GetValueOrDefault(station) ?? new CommissioningStationState();
        draft.Metrics["cylinderCompletions"] = state.CylinderCompletions;
        draft.Metrics["orderViolationCount"] = state.CylinderOrderViolationCount;
        if (state.CylinderOrderViolationCount > 0)
        {
            draft.Add("cylinder.order-violation", CommissioningSeverity.Error,
                ("order", state.LastCylinderOrderViolationOrder.ToString(CultureInfo.InvariantCulture)),
                ("previous", state.LastCylinderOrderViolationPrevious.ToString(CultureInfo.InvariantCulture)));
            draft.AutoStatus = CommissioningTaskStatus.Failed;
            draft.Summary = string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args)));
        }
        else if (state.CylinderCompletions > 0)
        {
            draft.AutoStatus = CommissioningTaskStatus.Passed;
            draft.Summary = CommissioningText.T("summary.cylinder.order.passed", CommissioningText.Args(("count", state.CylinderCompletions.ToString(CultureInfo.InvariantCulture))));
        }
        else
        {
            draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
            draft.Summary = CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting");
        }
        return draft;
    }

    // ---------------------------------------------------------------------
    // 伺服检查
    // ---------------------------------------------------------------------

    private static TaskDraft EvalServo(EvalContext ctx, CommissioningTaskRecord task)
    {
        var draft = new TaskDraft();
        var action = ctx.Doc.Actions.FirstOrDefault(a => a.Key == task.TargetId);
        if (action is null) { draft.AutoStatus = CommissioningTaskStatus.Blocked; return draft; }
        var state = ctx.Doc.Runtime.Actions.GetValueOrDefault(action.Key) ?? new CommissioningActionState();
        var missing = new List<string>();
        if (action.ActualTagId is null) missing.Add("实际位置信号");
        if (action.TargetTagId is null && action.TargetValue is null) missing.Add("目标位置信号或目标位置值");
        if (action.UnresolvedSignals.Count > 0) missing.AddRange(action.UnresolvedSignals.Select(s => $"未解析信号 {s}"));
        if (missing.Count > 0)
        {
            draft.Add("action.missing-signal", CommissioningSeverity.Warning, ("signals", string.Join("、", missing)));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("action.missing-signal", CommissioningText.Args(("signals", string.Join("、", missing)))))));
            return draft;
        }
        var tolerance = action.Tolerance ?? 1.0;
        draft.Metrics["tolerance"] = tolerance;
        draft.Metrics["moveCount"] = state.MoveCount;
        draft.Metrics["settleCount"] = state.SettleCount;
        draft.Metrics["deviationCount"] = state.DeviationCount;
        draft.Metrics["settleTimeoutCount"] = state.SettleTimeoutCount;
        draft.Metrics["completionCount"] = state.CompletionCount;
        if (state.LastDeviation is double lastDev) draft.Metrics["lastDeviation"] = lastDev;
        if (state.MaxDeviation is double maxDev) draft.Metrics["maxDeviation"] = maxDev;
        if (state.LastSettleMs is long lastSettle) draft.Metrics["lastSettleMs"] = lastSettle;
        if (state.MaxSettleMs is long maxSettle) draft.Metrics["maxSettleMs"] = maxSettle;
        if (action.TargetTagId is int targetTag) draft.Metrics["targetTagId"] = targetTag;
        if (action.ActualTagId is int actualTag) draft.Metrics["actualTagId"] = actualTag;

        if (state.DeviationCount > 0)
        {
            draft.Add("servo.position-deviation", CommissioningSeverity.Error,
                ("deviation", CommissioningText.Number(state.MaxDeviation ?? state.LastDeviation)),
                ("tolerance", CommissioningText.Number(tolerance)));
        }
        if (state.SettleTimeoutCount > 0)
            draft.Add("servo.settle-timeout", CommissioningSeverity.Error,
                ("timeout", CommissioningText.Duration(action.TimeoutMs)), ("count", state.SettleTimeoutCount.ToString(CultureInfo.InvariantCulture)));

        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (state.SettleCount > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.servo.passed", CommissioningText.Args(("count", state.SettleCount.ToString(CultureInfo.InvariantCulture)))),
            CommissioningTaskStatus.Failed => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    // ---------------------------------------------------------------------
    // 机器人检查
    // ---------------------------------------------------------------------

    private static TaskDraft EvalRobot(EvalContext ctx, CommissioningTaskRecord task)
    {
        var draft = new TaskDraft();
        var action = ctx.Doc.Actions.FirstOrDefault(a => a.Key == task.TargetId);
        if (action is null) { draft.AutoStatus = CommissioningTaskStatus.Blocked; return draft; }
        var state = ctx.Doc.Runtime.Actions.GetValueOrDefault(action.Key) ?? new CommissioningActionState();
        var missing = new List<string>();
        if (action.StartTagId is null) missing.Add("启动信号");
        if (action.DoneTagId is null && action.BusyTagId is null) missing.Add("完成信号或忙碌信号");
        if (action.UnresolvedSignals.Count > 0) missing.AddRange(action.UnresolvedSignals.Select(s => $"未解析信号 {s}"));
        if (missing.Count > 0)
        {
            draft.Add("action.missing-signal", CommissioningSeverity.Warning, ("signals", string.Join("、", missing)));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("action.missing-signal", CommissioningText.Args(("signals", string.Join("、", missing)))))));
            return draft;
        }
        draft.Metrics["handshakeCount"] = state.RobotHandshakeCount;
        draft.Metrics["faultCount"] = state.FaultCount;
        draft.Metrics["missingBusyCount"] = state.MissingBusyCount;
        draft.Metrics["missingDoneCount"] = state.MissingDoneCount;
        draft.Metrics["handshakeTimeoutCount"] = state.HandshakeTimeoutCount;
        draft.Metrics["handshakeConflictCount"] = state.HandshakeConflictCount;
        if (state.LastHandshakeMs is long lastHs) draft.Metrics["lastHandshakeMs"] = lastHs;
        if (state.MaxHandshakeMs is long maxHs) draft.Metrics["maxHandshakeMs"] = maxHs;

        if (state.MissingBusyCount > 0)
            draft.Add("robot.missing-busy", CommissioningSeverity.Warning, ("count", state.MissingBusyCount.ToString(CultureInfo.InvariantCulture)));
        if (state.MissingDoneCount > 0)
            draft.Add("robot.missing-done", CommissioningSeverity.Error, ("count", state.MissingDoneCount.ToString(CultureInfo.InvariantCulture)));
        if (state.FaultCount > 0)
            draft.Add("robot.fault-active", CommissioningSeverity.Error, ("count", state.FaultCount.ToString(CultureInfo.InvariantCulture)));
        if (state.HandshakeTimeoutCount > 0)
            draft.Add("robot.handshake-timeout", CommissioningSeverity.Error,
                ("timeout", CommissioningText.Duration(action.TimeoutMs)), ("count", state.HandshakeTimeoutCount.ToString(CultureInfo.InvariantCulture)));
        if (state.HandshakeConflictCount > 0)
            draft.Add("robot.handshake-conflict", CommissioningSeverity.Warning, ("count", state.HandshakeConflictCount.ToString(CultureInfo.InvariantCulture)));

        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (draft.HasWarning) draft.AutoStatus = CommissioningTaskStatus.Warning;
        else if (state.RobotHandshakeCount > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.robot.passed", CommissioningText.Args(
                ("count", state.RobotHandshakeCount.ToString(CultureInfo.InvariantCulture)), ("max", CommissioningText.Duration(state.MaxHandshakeMs)))),
            CommissioningTaskStatus.Failed or CommissioningTaskStatus.Warning => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    // ---------------------------------------------------------------------
    // 真空系统
    // ---------------------------------------------------------------------

    private static TaskDraft EvalVacuum(EvalContext ctx, CommissioningTaskRecord task)
    {
        var draft = new TaskDraft();
        var action = ctx.Doc.Actions.FirstOrDefault(a => a.Key == task.TargetId);
        if (action is null) { draft.AutoStatus = CommissioningTaskStatus.Blocked; return draft; }
        var state = ctx.Doc.Runtime.Actions.GetValueOrDefault(action.Key) ?? new CommissioningActionState();
        var missing = new List<string>();
        if (action.PressureTagId is null) missing.Add("真空压力信号");
        if (action.PressureMax is null) missing.Add("压力上限");
        if (action.StartTagId is null) missing.Add("开始信号");
        if (action.UnresolvedSignals.Count > 0) missing.AddRange(action.UnresolvedSignals.Select(s => $"未解析信号 {s}"));
        if (action.MissingParams.Count > 0) missing.AddRange(action.MissingParams);
        if (missing.Count > 0)
        {
            draft.Add("action.missing-signal", CommissioningSeverity.Warning, ("signals", string.Join("、", missing.Distinct())));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("action.missing-signal", CommissioningText.Args(("signals", string.Join("、", missing.Distinct())))))));
            return draft;
        }
        var limit = action.PressureMax!.Value;

        if (task.Key.StartsWith("vacuum:establish:", StringComparison.Ordinal))
        {
            draft.Metrics["vacuumCycleCount"] = state.VacuumCycleCount;
            draft.Metrics["establishTimeoutCount"] = state.EstablishTimeoutCount;
            draft.Metrics["limitMs"] = action.EstablishMs;
            if (state.LastEstablishMs is long last) draft.Metrics["lastEstablishMs"] = last;
            if (state.MaxEstablishMs is long max) draft.Metrics["maxEstablishMs"] = max;
            if (state.EstablishTimeoutCount > 0 || (state.MaxEstablishMs is long obsMax && obsMax > action.EstablishMs))
            {
                draft.Add("vacuum.establish-timeout", CommissioningSeverity.Error,
                    ("max", CommissioningText.Duration(state.MaxEstablishMs ?? state.LastEstablishMs)),
                    ("limit", CommissioningText.Duration(action.EstablishMs)));
            }
            if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
            else if (state.MaxEstablishMs is not null && state.EstablishTimeoutCount == 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
            else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
            draft.Summary = draft.AutoStatus switch
            {
                CommissioningTaskStatus.Passed => CommissioningText.T("summary.vacuum.establish.passed", CommissioningText.Args(("max", CommissioningText.Duration(state.MaxEstablishMs)))),
                CommissioningTaskStatus.Failed => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
                _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
            };
            return draft;
        }

        // 压力稳定性
        draft.Metrics["vacuumCycleCount"] = state.VacuumCycleCount;
        draft.Metrics["pressureSamples"] = state.PressureSamples;
        draft.Metrics["instabilityCount"] = state.InstabilityCount;
        draft.Metrics["vacuumLossCount"] = state.VacuumLossCount;
        draft.Metrics["pressureLimit"] = limit;
        if (action.StabilityBand is double band) draft.Metrics["stabilityBand"] = band;
        if (state.PressureLast is double pLast) draft.Metrics["pressureLast"] = pLast;
        if (state.PressureMinSeen is double pMin) draft.Metrics["pressureMinObserved"] = pMin;
        if (state.PressureMaxSeen is double pMax) draft.Metrics["pressureMaxObserved"] = pMax;
        if (state.PressureSamples > 0)
        {
            var mean = state.PressureSum / state.PressureSamples;
            draft.Metrics["pressureAvg"] = mean;
            var variance = Math.Max(0, state.PressureSumSquares / state.PressureSamples - mean * mean);
            draft.Metrics["pressureStdDev"] = Math.Sqrt(variance);
        }
        if (state.VacuumLossCount > 0)
            draft.Add("vacuum.pressure-loss", CommissioningSeverity.Error, ("limit", CommissioningText.Number(limit)), ("count", state.VacuumLossCount.ToString(CultureInfo.InvariantCulture)));
        if (state.InstabilityCount > 0 && action.StabilityBand is double stabilityBand)
        {
            var range = (state.PressureMaxSeen ?? 0) - (state.PressureMinSeen ?? 0);
            draft.Add("vacuum.pressure-unstable", CommissioningSeverity.Warning,
                ("range", CommissioningText.Number(range)), ("band", CommissioningText.Number(stabilityBand)),
                ("count", state.InstabilityCount.ToString(CultureInfo.InvariantCulture)));
        }
        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (draft.HasWarning) draft.AutoStatus = CommissioningTaskStatus.Warning;
        else if (state.MaxEstablishMs is not null && state.PressureSamples > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.vacuum.stability.passed", CommissioningText.Args(
                ("samples", state.PressureSamples.ToString(CultureInfo.InvariantCulture)),
                ("min", CommissioningText.Number(state.PressureMinSeen)), ("max", CommissioningText.Number(state.PressureMaxSeen)))),
            CommissioningTaskStatus.Failed or CommissioningTaskStatus.Warning => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    // ---------------------------------------------------------------------
    // 工序检查
    // ---------------------------------------------------------------------

    private static TaskDraft EvalSequence(EvalContext ctx, CommissioningTaskRecord task)
    {
        var draft = new TaskDraft();
        var station = task.TargetId;
        var ordered = CommissioningObservation.OrderedActions(ctx.Doc, station);
        if (ordered.Count < 2)
        {
            draft.Add("sequence.insufficient-steps", CommissioningSeverity.Warning, ("count", ordered.Count.ToString(CultureInfo.InvariantCulture)));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("sequence.insufficient-steps", CommissioningText.Args(("count", ordered.Count.ToString(CultureInfo.InvariantCulture)))))));
            return draft;
        }
        var state = ctx.Doc.Runtime.Stations.GetValueOrDefault(station) ?? new CommissioningStationState();
        draft.Metrics["completedCycles"] = state.CompletedCycles;
        draft.Metrics["skippedCount"] = state.SkippedCount;
        draft.Metrics["repeatedCount"] = state.RepeatedCount;
        draft.Metrics["outOfOrderCount"] = state.OutOfOrderCount;
        draft.Metrics["stepCount"] = ordered.Select(a => a.Order).Distinct().Count();
        var detail = state.LastSequenceDetail ?? "";
        if (state.SkippedCount > 0) draft.Add("sequence.skipped", CommissioningSeverity.Error, ("detail", detail));
        if (state.OutOfOrderCount > 0) draft.Add("sequence.out-of-order", CommissioningSeverity.Error, ("detail", detail));
        if (state.RepeatedCount > 0) draft.Add("sequence.repeated", CommissioningSeverity.Warning, ("detail", detail));

        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (draft.HasWarning) draft.AutoStatus = CommissioningTaskStatus.Warning;
        else if (state.CompletedCycles > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.sequence.passed", CommissioningText.Args(("cycles", state.CompletedCycles.ToString(CultureInfo.InvariantCulture)))),
            CommissioningTaskStatus.Failed or CommissioningTaskStatus.Warning => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    // ---------------------------------------------------------------------
    // 节拍检查
    // ---------------------------------------------------------------------

    private static TaskDraft EvalTakt(EvalContext ctx, CommissioningTaskRecord task)
    {
        if (task.Key == "takt:bottleneck") return EvalBottleneck(ctx, task);
        var draft = new TaskDraft();
        var station = task.TargetId;
        var record = ctx.Doc.Stations.FirstOrDefault(s => string.Equals(s.Name, station, StringComparison.Ordinal));
        if (record is null || record.TaktTargetMs <= 0)
        {
            draft.Add("takt.no-requirement", CommissioningSeverity.Warning, ("station", station));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("takt.no-requirement"))));
            return draft;
        }
        var state = ctx.Doc.Runtime.Stations.GetValueOrDefault(station) ?? new CommissioningStationState();
        var target = record.TaktTargetMs;
        var waitLimit = record.MaxWaitMs ?? ctx.Doc.Thresholds.DefaultWaitMs;
        draft.Metrics["targetMs"] = target;
        draft.Metrics["completedCycles"] = state.CompletedCycles;
        draft.Metrics["overTaktCount"] = state.OverTaktCount;
        draft.Metrics["waitExceededCount"] = state.WaitExceededCount;
        draft.Metrics["waitLimitMs"] = waitLimit;
        if (state.LastCycleMs is long lastCycle) draft.Metrics["lastCycleMs"] = lastCycle;
        if (state.MaxCycleMs is long maxCycle) draft.Metrics["maxCycleMs"] = maxCycle;
        if (state.CompletedCycles > 0) draft.Metrics["avgCycleMs"] = state.CycleSumMs / state.CompletedCycles;
        if (state.MaxWaitMs is long maxWait) draft.Metrics["maxWaitMs"] = maxWait;

        if (state.OverTaktCount > 0 || (state.MaxCycleMs is long observedMax && observedMax > target))
        {
            draft.Add("takt.cycle-exceeded", CommissioningSeverity.Error,
                ("max", CommissioningText.Duration(state.MaxCycleMs ?? state.LastCycleMs)),
                ("target", CommissioningText.Duration(target)),
                ("count", state.OverTaktCount.ToString(CultureInfo.InvariantCulture)));
        }
        var overActions = ctx.Doc.Actions
            .Where(a => string.Equals(a.Station, station, StringComparison.Ordinal) && a.TaktMs > 0)
            .Select(a => (Action: a, State: ctx.Doc.Runtime.Actions.GetValueOrDefault(a.Key)))
            .Where(x => x.State?.MaxDurationMs is long duration && duration > x.Action.TaktMs)
            .OrderByDescending(x => x.State!.MaxDurationMs)
            .ToList();
        draft.Metrics["timedOutActions"] = overActions.Count;
        if (overActions.Count > 0)
        {
            var worst = overActions[0];
            draft.Add("takt.action-timeout", CommissioningSeverity.Error,
                ("action", worst.Action.Name),
                ("actual", CommissioningText.Duration(worst.State!.MaxDurationMs)),
                ("target", CommissioningText.Duration(worst.Action.TaktMs)));
        }
        if (state.WaitExceededCount > 0)
        {
            draft.Add("takt.wait-exceeded", CommissioningSeverity.Warning,
                ("max", CommissioningText.Duration(state.MaxWaitMs)),
                ("limit", CommissioningText.Duration(waitLimit)),
                ("count", state.WaitExceededCount.ToString(CultureInfo.InvariantCulture)));
        }

        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (draft.HasWarning) draft.AutoStatus = CommissioningTaskStatus.Warning;
        else if (state.CompletedCycles > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.takt.passed", CommissioningText.Args(
                ("max", CommissioningText.Duration(state.MaxCycleMs)), ("target", CommissioningText.Duration(target)))),
            CommissioningTaskStatus.Failed or CommissioningTaskStatus.Warning => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    public static CommissioningBottleneckView BuildBottleneck(CommissioningSessionDocument doc)
    {
        var view = new CommissioningBottleneckView();
        foreach (var record in doc.Stations.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            var state = doc.Runtime.Stations.GetValueOrDefault(record.Name);
            var cycle = state?.MaxCycleMs ?? state?.LastCycleMs;
            double? ratio = cycle is long c && record.TaktTargetMs > 0 ? Math.Round(c / (double)record.TaktTargetMs, 4) : null;
            view.Stations.Add(new CommissioningTaktStationView
            {
                Station = record.Name,
                TaktTargetMs = record.TaktTargetMs > 0 ? record.TaktTargetMs : null,
                CompletedCycles = state?.CompletedCycles ?? 0,
                LastCycleMs = state?.LastCycleMs,
                MaxCycleMs = state?.MaxCycleMs,
                AvgCycleMs = state is { CompletedCycles: > 0 } ? Math.Round(state.CycleSumMs / state.CompletedCycles, 1) : null,
                MaxWaitMs = state?.MaxWaitMs,
                LoadRatio = ratio
            });
        }
        var candidates = view.Stations.Where(s => s.MaxCycleMs is not null).ToList();
        if (candidates.Count > 0)
        {
            var bottleneck = candidates.OrderByDescending(s => s.LoadRatio ?? -1).ThenByDescending(s => s.MaxCycleMs).First();
            bottleneck.Bottleneck = true;
            view.Station = bottleneck.Station;
            view.CycleMs = bottleneck.MaxCycleMs;
            view.TaktTargetMs = bottleneck.TaktTargetMs;
            view.LoadRatio = bottleneck.LoadRatio;
        }
        return view;
    }

    private static TaskDraft EvalBottleneck(EvalContext ctx, CommissioningTaskRecord task)
    {
        var draft = new TaskDraft();
        var view = BuildBottleneck(ctx.Doc);
        draft.Metrics["stationCount"] = view.Stations.Count;
        draft.Metrics["stationWithData"] = view.Stations.Count(s => s.MaxCycleMs is not null);
        if (view.Station is null)
        {
            draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
            draft.Summary = CommissioningText.T("takt.bottleneck.none");
            return draft;
        }
        draft.Metrics["bottleneckCycleMs"] = view.CycleMs ?? 0;
        if (view.TaktTargetMs is long target) draft.Metrics["bottleneckTargetMs"] = target;
        if (view.LoadRatio is double ratio) draft.Metrics["bottleneckRatio"] = ratio;
        draft.Details["bottleneckStation"] = view.Station;
        draft.Add("takt.bottleneck", CommissioningSeverity.Info,
            ("station", view.Station),
            ("cycle", CommissioningText.Duration(view.CycleMs)),
            ("target", view.TaktTargetMs is long t ? CommissioningText.Duration(t) : "-"),
            ("ratio", view.LoadRatio is double r ? r.ToString("P0", CultureInfo.InvariantCulture) : "-"));
        var over = view.Stations.Any(s => s.LoadRatio is > 1.0);
        draft.AutoStatus = over ? CommissioningTaskStatus.Failed : CommissioningTaskStatus.Passed;
        draft.Summary = CommissioningText.T("takt.bottleneck", CommissioningText.Args(
            ("station", view.Station), ("cycle", CommissioningText.Duration(view.CycleMs)),
            ("target", view.TaktTargetMs is long tv ? CommissioningText.Duration(tv) : "-"),
            ("ratio", view.LoadRatio is double rv ? rv.ToString("P0", CultureInfo.InvariantCulture) : "-")));
        return draft;
    }

    // ---------------------------------------------------------------------
    // 报警检查
    // ---------------------------------------------------------------------

    private static string AlarmTaskKey(int ruleId) => $"alarm:rule:{ruleId.ToString(CultureInfo.InvariantCulture)}";

    private static void EnsureAlarmTasks(CommissioningSessionDocument doc, CommissioningAlarmSnapshot? alarms)
    {
        if (alarms is null) return;
        foreach (var rule in alarms.Rules)
        {
            var key = AlarmTaskKey(rule.RuleId);
            if (doc.Tasks.Any(t => t.Key == key)) continue;
            var display = string.IsNullOrWhiteSpace(rule.Message)
                ? $"{rule.TagName ?? "#" + rule.TagId.ToString(CultureInfo.InvariantCulture)}"
                : rule.Message!;
            doc.Tasks.Add(new CommissioningTaskRecord
            {
                Key = key,
                Category = CommissioningCategories.Alarm,
                Title = CommissioningText.T("title.alarm", CommissioningText.Args(("name", display))),
                TargetType = "alarm",
                TargetId = rule.RuleId.ToString(CultureInfo.InvariantCulture),
                TargetName = display,
                Requirement = CommissioningText.T("req.alarm")
            });
        }
    }

    private static TaskDraft EvalAlarm(EvalContext ctx, CommissioningTaskRecord task)
    {
        var t = ctx.Doc.Thresholds;
        var draft = new TaskDraft();
        var alarms = ctx.Alarms;
        if (alarms is null || !int.TryParse(task.TargetId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ruleId))
        {
            draft.AutoStatus = CommissioningTaskStatus.Pending;
            return draft;
        }
        var rule = alarms.Rules.FirstOrDefault(r => r.RuleId == ruleId);
        if (rule is null || !alarms.KnownTagIds.Contains(rule.TagId))
        {
            draft.Add("alarm.missing-tag", CommissioningSeverity.Error, ("tagId", rule?.TagId.ToString(CultureInfo.InvariantCulture) ?? "?"));
            draft.AutoStatus = CommissioningTaskStatus.Blocked;
            draft.Summary = CommissioningText.T("summary.blocked", CommissioningText.Args(("reason", CommissioningText.T("alarm.missing-tag", CommissioningText.Args(("tagId", rule?.TagId.ToString(CultureInfo.InvariantCulture) ?? "?"))))));
            return draft;
        }
        var since = Math.Max(ctx.Doc.MonitoringStartedTs ?? 0, task.EvidenceSinceTs ?? 0);
        var events = alarms.Events.Where(e => e.RuleId == ruleId && e.StartTs >= since && !e.Simulated).ToList();
        var active = events.Where(e => e.EndTs is null).ToList();
        var overdue = active.Where(e => ctx.Now - e.StartTs > t.AlarmTimeoutMs).ToList();
        var unacked = events.Where(e => e.AckTs is null && (e.EndTs is not null || ctx.Now - e.StartTs > t.AlarmTimeoutMs)).ToList();
        var mismatch = events.Count(e => e.TagId is not null && e.TagId != rule.TagId);
        var recoveryMax = events.Where(e => e.EndTs is not null).Select(e => e.EndTs!.Value - e.StartTs).DefaultIfEmpty(0).Max();
        var ackMax = events.Where(e => e.AckTs is not null).Select(e => Math.Max(0, e.AckTs!.Value - e.StartTs)).DefaultIfEmpty(0).Max();

        draft.Metrics["triggers"] = events.Count;
        draft.Metrics["recovered"] = events.Count(e => e.EndTs is not null);
        draft.Metrics["active"] = active.Count;
        draft.Metrics["overdue"] = overdue.Count;
        draft.Metrics["unacknowledged"] = unacked.Count;
        draft.Metrics["mismatch"] = mismatch;
        draft.Metrics["maxRecoveryMs"] = recoveryMax;
        draft.Metrics["maxAckMs"] = ackMax;
        draft.Metrics["alarmTimeoutMs"] = t.AlarmTimeoutMs;
        draft.Details["tagId"] = rule.TagId.ToString(CultureInfo.InvariantCulture);
        if (rule.TagName is not null) draft.Details["tagName"] = rule.TagName;

        if (mismatch > 0) draft.Add("alarm.binding-mismatch", CommissioningSeverity.Warning, ("count", mismatch.ToString(CultureInfo.InvariantCulture)));
        if (overdue.Count > 0)
        {
            var oldest = overdue.Min(e => e.StartTs);
            draft.Add("alarm.not-recovered", CommissioningSeverity.Error, ("elapsed", CommissioningText.Duration(ctx.Now - oldest)));
        }
        if (unacked.Count > 0)
        {
            var oldest = unacked.Min(e => e.StartTs);
            draft.Add("alarm.unacknowledged", CommissioningSeverity.Warning, ("elapsed", CommissioningText.Duration(ctx.Now - oldest)));
        }
        if (events.Count == 0 && ctx.Active && ctx.Now - since >= t.AlarmTimeoutMs)
            draft.Add("alarm.not-triggered", CommissioningSeverity.Warning, ("tagId", rule.TagId.ToString(CultureInfo.InvariantCulture)));

        if (draft.HasError) draft.AutoStatus = CommissioningTaskStatus.Failed;
        else if (draft.HasWarning) draft.AutoStatus = CommissioningTaskStatus.Warning;
        else if (events.Count > 0) draft.AutoStatus = CommissioningTaskStatus.Passed;
        else draft.AutoStatus = ctx.Monitoring ? CommissioningTaskStatus.Unverified : CommissioningTaskStatus.Pending;
        draft.Summary = draft.AutoStatus switch
        {
            CommissioningTaskStatus.Passed => CommissioningText.T("summary.alarm.passed", CommissioningText.Args(("triggers", events.Count.ToString(CultureInfo.InvariantCulture)))),
            CommissioningTaskStatus.Failed or CommissioningTaskStatus.Warning => string.Join("；", draft.Findings.Select(f => CommissioningText.T(f.Code, f.Args))),
            _ => CommissioningText.T(ctx.Monitoring ? "summary.unverified" : "summary.waiting")
        };
        return draft;
    }

    // ---------------------------------------------------------------------
    // 问题清单同步：发现出现即生成问题；整改期/复验后再次出现则自动重开
    // ---------------------------------------------------------------------

    private static void SyncIssues(CommissioningSessionDocument doc, long now)
    {
        foreach (var task in doc.Tasks)
        {
            foreach (var finding in task.Findings)
            {
                if (finding.Severity == CommissioningSeverity.Info) continue;
                var existing = doc.Issues.Where(i => i.TaskKey == task.Key && i.Code == finding.Code)
                    .OrderByDescending(i => i.FoundTs).FirstOrDefault();
                if (existing is null)
                {
                    doc.IssueSeq++;
                    doc.Issues.Add(new CommissioningIssueRecord
                    {
                        Id = $"CI-{doc.IssueSeq:0000}",
                        TaskKey = task.Key,
                        Category = task.Category,
                        Code = finding.Code,
                        Severity = finding.Severity,
                        Title = finding.Message,
                        Description = finding.Message,
                        TargetType = task.TargetType,
                        TargetId = task.TargetId,
                        TargetName = task.TargetName,
                        Status = CommissioningIssueStatus.Open,
                        FoundTs = finding.FirstTs > 0 ? finding.FirstTs : now,
                        LastSeenTs = now,
                        UpdatedTs = now
                    });
                    continue;
                }
                if (CommissioningIssueStatus.IsActive(existing.Status))
                {
                    existing.LastSeenTs = now;
                    existing.Title = finding.Message;
                    existing.Description = finding.Message;
                    existing.Severity = finding.Severity;
                    existing.UpdatedTs = now;
                    // 已标记整改后，复验窗口内又出现同一发现 → 自动重开，等待再次整改/复验。
                    if (existing.Status == CommissioningIssueStatus.Rectified && existing.RectifiedTs is long rectifiedTs && finding.FirstTs > rectifiedTs)
                    {
                        existing.Status = CommissioningIssueStatus.Reopened;
                        existing.ReopenedTs = now;
                    }
                }
                else
                {
                    var closedTs = existing.VerifiedTs ?? existing.ClosedTs ?? existing.UpdatedTs;
                    if (finding.FirstTs > closedTs)
                    {
                        existing.Status = CommissioningIssueStatus.Reopened;
                        existing.ReopenedTs = now;
                        existing.LastSeenTs = now;
                        existing.UpdatedTs = now;
                        existing.Title = finding.Message;
                        existing.Description = finding.Message;
                        existing.Severity = finding.Severity;
                    }
                }
            }
        }
    }
}