namespace Scada.Server.Projects;

// 删除测点被拦截时的结构化引用位置（全部列出，不截断）。
public sealed record ProjectTagReferenceLocation(string Category, string CategoryLabel, int Id, string Name, string? Detail);
public sealed record ProjectDeletedTagReference(string TagKey, string TagName, IReadOnlyList<ProjectTagReferenceLocation> References)
{
    public IReadOnlyList<string> Locations => References
        .Select(r => string.IsNullOrWhiteSpace(r.Detail) ? $"{r.CategoryLabel}「{r.Name}」" : $"{r.CategoryLabel}「{r.Name}」（{r.Detail}）")
        .ToList();
}

// 发布/回滚预检查：每一项给出是否通过、是否阻断以及说明。
public sealed record ProjectPrecheckItem(string Key, string Label, bool Passed, bool Blocking, string Detail);

// 回滚边界声明：只动配置，不回滚历史生产数据，也不自动执行任何控制动作。
public sealed record ProjectPrecheckGuarantees(
    bool HistoryUntouched,
    bool ProductionDataUntouched,
    bool ControlActionsExecuted,
    string HistoryStatement,
    string ControlStatement,
    string AtomicPublishStatement);

public sealed record ProjectPrecheck(
    bool Passed,
    string Summary,
    IReadOnlyList<ProjectPrecheckItem> Items,
    ProjectPrecheckGuarantees Guarantees);

public static class ProjectPrecheckBuilder
{
    public static ProjectPrecheckGuarantees Guarantees { get; } = new(
        HistoryUntouched: true,
        ProductionDataUntouched: true,
        ControlActionsExecuted: false,
        HistoryStatement: "回滚只写配置库（区域、设备、测点与组态），不删除也不回退历史样本、报警历史、生产批次、配方下发记录等历史/生产数据。",
        ControlStatement: "回滚只恢复组态定义，不启动顺控、不下发配方、不重放历史控制命令，也不自动执行任何控制动作。",
        AtomicPublishStatement: "发布在单个配置事务内完成：校验或写入失败会整体回滚且不触碰运行时；运行时重载失败时旧配置快照继续运行，可稍后重试生效。");

    public static ProjectPrecheck Build(ProjectApplyResult result, bool mirror, string? changeReason)
    {
        var items = new List<ProjectPrecheckItem>();
        var blocking = result.Errors.Count > 0 || result.Forbidden.Count > 0;
        var validationDetail = blocking
            ? string.Join("；", result.Errors.Concat(result.Forbidden).Take(5))
            : "配置校验通过：所有对象与引用合法，可以发布";
        items.Add(new("validation", "配置合法性检查", !blocking, true, validationDetail));

        var refs = result.DeletedTagReferences ?? [];
        var refDetail = refs.Count == 0
            ? "没有因删除测点而被拦截的残留引用"
            : string.Join("；", refs.Select(item => $"测点「{item.TagName}」仍被 {item.References.Count} 处引用：{string.Join("、", item.Locations)}"));
        items.Add(new("tag.references", "删除测点引用检查", refs.Count == 0, true, refDetail));

        if (mirror)
        {
            var integrityOk = string.IsNullOrEmpty(result.VersionIntegrityError);
            items.Add(new("version.integrity", "目标版本完整性", integrityOk, true,
                integrityOk ? "版本内容 SHA-256 与保存时一致" : result.VersionIntegrityError!));
        }

        var upgrades = result.CompatibilityUpgrades ?? [];
        items.Add(new("package.compatibility", "旧版本工程文件兼容", true, false,
            upgrades.Count == 0 ? "工程包格式为当前版本（format=1）" : string.Join("；", upgrades)));

        var snapshotDetail = mirror
            ? "发布前将自动保存当前配置快照（若当前配置已与最新版本一致则复用该版本），发布后追加回滚版本"
            : "发布前将自动保存当前配置快照（若当前配置已与最新版本一致则复用该版本），发布后追加导入版本";
        items.Add(new("publish.snapshot", "发布前配置快照", true, false, snapshotDetail));

        items.Add(new("failure.atomic", "发布失败保护", true, false, Guarantees.AtomicPublishStatement));

        items.Add(new("rollback.boundaries", "历史数据与控制动作隔离", true, false,
            mirror ? $"{Guarantees.HistoryStatement} {Guarantees.ControlStatement}" : Guarantees.HistoryStatement));

        var operatorName = string.IsNullOrWhiteSpace(result.Operator) ? "system" : result.Operator!;
        var reasonText = string.IsNullOrWhiteSpace(changeReason) ? "未填写（使用操作名称）" : changeReason!.Trim();
        items.Add(new("operator.audit", "操作人与变更原因记录", true, false, $"操作人：{operatorName}；变更原因：{reasonText}"));

        var passed = items.All(item => !item.Blocking || item.Passed);
        return new ProjectPrecheck(passed, passed ? "预检查通过，可以发布" : "预检查未通过，不能发布", items, Guarantees);
    }
}