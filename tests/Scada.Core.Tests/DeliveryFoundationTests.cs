using Scada.Core.Models;

namespace Scada.Core.Tests;

/// <summary>B0-3 / B0-4 公共底座：交付清单稳定摘要 + 统一交付任务状态机。</summary>
public sealed class DeliveryFoundationTests
{
    private const string GoldenDigest = "c10b83a71674321fd859938f943194b7d2a77b6acf087692a58358a3d1ad10e1";

    [Fact]
    public void ManifestDigestIsStableAndMatchesGoldenSample()
    {
        var first = ComputeGolden();
        var second = ComputeGolden();
        Assert.Equal(first, second);
        Assert.Equal(GoldenDigest, first);
        Assert.Equal(64, first.Length);
        Assert.Equal(first.ToLowerInvariant(), first);
    }

    [Fact]
    public void ManifestDigestChangesWithEveryStableField()
    {
        var baseline = ComputeGolden();
        var variants = new[]
        {
            ComputeGolden(siteId: "site-B"),
            ComputeGolden(projectId: "proj-other"),
            ComputeGolden(productVersion: "2026.13"),
            ComputeGolden(configVersion: "43"),
            ComputeGolden(configContentHash: "abc124"),
            ComputeGolden(templateVersion: "vacuum-cleaner-test@1.0.1"),
            ComputeGolden(brandVersion: "brand-r4"),
            ComputeGolden(languagePackVersion: "en-US-r7")
        };
        Assert.All(variants, variant => Assert.NotEqual(baseline, variant));
        Assert.Equal(variants.Length, variants.Distinct().Count());
    }

    [Fact]
    public void ManifestDigestIsUnambiguousAcrossFieldBoundariesAndNulls()
    {
        // 长度前缀保证不同字段切分不会拼出相同输入。
        var left = DeliveryManifestDigest.Compute("a", "bc", "p", "c", "h", "t", "b", "l");
        var right = DeliveryManifestDigest.Compute("ab", "c", "p", "c", "h", "t", "b", "l");
        Assert.NotEqual(left, right);

        // null 与空串等价，均按空值参与摘要。
        var withNull = DeliveryManifestDigest.Compute("site", "proj", "p", "c", null!, "t", "b", "l");
        var withEmpty = DeliveryManifestDigest.Compute("site", "proj", "p", "c", "", "t", "b", "l");
        Assert.Equal(withEmpty, withNull);

        // 摘要输入只有 8 个稳定字段：生成时间、操作者不参与计算，签名上也不接受。
        Assert.Equal(8, DeliveryManifestDigest.StableFields.Count);
        var parameters = typeof(DeliveryManifestDigest).GetMethod(nameof(DeliveryManifestDigest.Compute))!.GetParameters();
        Assert.Equal(DeliveryManifestDigest.StableFields, parameters.Select(parameter => parameter.Name ?? "").ToArray());
    }

    [Fact]
    public void ConfigurationTaskFollowsPreviewToEffectiveOrRollbackPath()
    {
        string[] path =
        [
            DeliveryTaskState.Previewed, DeliveryTaskState.Approved, DeliveryTaskState.Executing,
            DeliveryTaskState.SavedPendingPublish, DeliveryTaskState.Effective, DeliveryTaskState.RolledBack
        ];
        for (var i = 0; i < path.Length - 1; i++)
            Assert.True(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind, path[i], path[i + 1]),
                $"{path[i]} -> {path[i + 1]} 应为合法转换");

        Assert.True(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind,
            DeliveryTaskState.Failed, DeliveryTaskState.RolledBack));

        // 不得跳过阶段、回退到更早阶段、或在终态后继续变更。
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind,
            DeliveryTaskState.Previewed, DeliveryTaskState.Effective));
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind,
            DeliveryTaskState.Approved, DeliveryTaskState.Previewed));
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind,
            DeliveryTaskState.Effective, DeliveryTaskState.Failed));
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind,
            DeliveryTaskState.SavedPendingPublish, DeliveryTaskState.SavedPendingPublish));
        Assert.True(DeliveryTaskState.IsTerminal(DeliveryTaskState.ConfigurationKind, DeliveryTaskState.RolledBack));
        Assert.False(DeliveryTaskState.IsTerminal(DeliveryTaskState.ConfigurationKind, DeliveryTaskState.Effective));
    }

    [Fact]
    public void ExportTaskOnlyMovesGeneratedReviewedArchived()
    {
        Assert.Equal([DeliveryTaskState.Generated, DeliveryTaskState.Reviewed, DeliveryTaskState.Archived],
            DeliveryTaskState.ExportStates);
        Assert.True(DeliveryTaskState.CanTransition(DeliveryTaskState.ExportKind,
            DeliveryTaskState.Generated, DeliveryTaskState.Reviewed));
        Assert.True(DeliveryTaskState.CanTransition(DeliveryTaskState.ExportKind,
            DeliveryTaskState.Reviewed, DeliveryTaskState.Archived));
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ExportKind,
            DeliveryTaskState.Generated, DeliveryTaskState.Archived));
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ExportKind,
            DeliveryTaskState.Reviewed, DeliveryTaskState.Failed));
        Assert.True(DeliveryTaskState.IsTerminal(DeliveryTaskState.ExportKind, DeliveryTaskState.Archived));

        // 两类任务的状态集合不混用。
        Assert.False(DeliveryTaskState.IsKnownState(DeliveryTaskState.ExportKind, DeliveryTaskState.Effective));
        Assert.False(DeliveryTaskState.IsKnownState(DeliveryTaskState.ConfigurationKind, DeliveryTaskState.Archived));
        Assert.False(DeliveryTaskState.IsKnownState(DeliveryTaskState.ConfigurationKind, "mystery"));
        Assert.False(DeliveryTaskState.IsKnownKind("other"));
    }

    [Fact]
    public void UnknownStateCannotTransitionOrLookLikeSuccess()
    {
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind, "mystery", DeliveryTaskState.Effective));
        Assert.False(DeliveryTaskState.CanTransition(DeliveryTaskState.ConfigurationKind, DeliveryTaskState.Previewed, "mystery"));
        Assert.False(DeliveryTaskState.CanTransition(null, DeliveryTaskState.Previewed, DeliveryTaskState.Approved));
        Assert.False(DeliveryTaskState.IsTerminal(DeliveryTaskState.ConfigurationKind, "mystery"));
        Assert.Equal("未知状态（mystery）", DeliveryTaskState.Label(DeliveryTaskState.ConfigurationKind, "mystery"));
        Assert.Equal("未知状态（空）", DeliveryTaskState.Label(DeliveryTaskState.ConfigurationKind, null));
        Assert.Equal("已保存待发布", DeliveryTaskState.Label(DeliveryTaskState.ConfigurationKind, DeliveryTaskState.SavedPendingPublish));
        Assert.Equal("已归档", DeliveryTaskState.Label(DeliveryTaskState.ExportKind, DeliveryTaskState.Archived));
        Assert.Equal(7, DeliveryTaskState.ConfigurationStates.Distinct().Count());
        Assert.Equal(3, DeliveryTaskState.ExportStates.Distinct().Count());
    }

    private static string ComputeGolden(
        string siteId = "site-A",
        string projectId = "proj-vacuum",
        string productVersion = "2026.12",
        string configVersion = "42",
        string configContentHash = "abc123",
        string templateVersion = "vacuum-cleaner-test@1.0.0",
        string brandVersion = "brand-r3",
        string languagePackVersion = "zh-CN-r7") =>
        DeliveryManifestDigest.Compute(siteId, projectId, productVersion, configVersion, configContentHash,
            templateVersion, brandVersion, languagePackVersion);
}
