using System.Text.Json;
using Scada.Server.Projects;
using Scada.Tests;

namespace Scada.Server.Tests;

/// <summary>
/// B0-5 联调数据集契约、性能基线方法与包格式兼容门禁。
/// </summary>
public sealed class DeliveryBaselineTests
{
    [Fact]
    public void P95TakesThe29thOf30SortedSamples()
    {
        var samples = Enumerable.Range(1, 30).Select(value => (long)value).Reverse().ToArray();
        Assert.Equal(29, DeliveryBaseline.P95(samples));

        // 小样本/边界：单样本返回自身；20 个样本第 ceil(19)=19 项；大量重复值不受排序稳定性影响。
        Assert.Equal(7, DeliveryBaseline.P95([7]));
        Assert.Equal(19, DeliveryBaseline.P95(Enumerable.Range(1, 20).Select(v => (long)v).ToArray()));
        Assert.Equal(5, DeliveryBaseline.P95([5, 5, 5]));
        Assert.Throws<ArgumentException>(() => DeliveryBaseline.P95([]));
        Assert.Equal(30, DeliveryBaseline.Worst([1, 30, 12]));
        Assert.Throws<ArgumentException>(() => DeliveryBaseline.Worst([]));
    }

    [Fact]
    public void MeasureShortTaskExcludesWarmupAndLongTaskTakesWorst()
    {
        var calls = 0;
        var p95 = DeliveryBaseline.MeasureShortTaskP95(() => calls++);
        Assert.Equal(DeliveryBaseline.ShortWarmupRuns + DeliveryBaseline.ShortMeasuredRuns, calls);
        Assert.True(p95 >= 0);

        calls = 0;
        var worst = DeliveryBaseline.MeasureLongTaskWorst(() => calls++);
        Assert.Equal(DeliveryBaseline.LongTaskRuns, calls);
        Assert.True(worst >= 0);

        // 执行体异常必须原样抛出，不能被基线工具吞掉变成“耗时正常”。
        Assert.Throws<InvalidOperationException>(() => DeliveryBaseline.MeasureShortTaskP95(
            () => throw new InvalidOperationException("boom"), warmupRuns: 0, measuredRuns: 1));
    }

    [Fact]
    public void SeedFixturePinsAgreedDatasetAndBaselineParameters()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath("seed.json")));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schema").GetInt32());

        var dataset = root.GetProperty("dataset");
        Assert.Equal(2, dataset.GetProperty("areas").GetInt32());
        Assert.Equal(10, dataset.GetProperty("devices").GetInt32());
        Assert.Equal(1000, dataset.GetProperty("tags").GetInt32());
        Assert.Equal(100, dataset.GetProperty("alarmRules").GetInt32());
        Assert.Equal(10, dataset.GetProperty("screens").GetInt32());
        Assert.Equal(3, dataset.GetProperty("recipes").GetInt32());
        Assert.Equal(1, dataset.GetProperty("scripts").GetInt32());
        Assert.Equal(1, dataset.GetProperty("crossAreaReferences").GetInt32());

        var compatibility = root.GetProperty("compatibilitySamples");
        Assert.Equal(1, compatibility.GetProperty("legacyProjectsWithoutFormat").GetInt32());
        Assert.Equal(1, compatibility.GetProperty("historicalVersionProjects").GetInt32());

        var performance = root.GetProperty("performance");
        Assert.Equal(DeliveryBaseline.ShortWarmupRuns, performance.GetProperty("warmupRuns").GetInt32());
        Assert.Equal(DeliveryBaseline.ShortMeasuredRuns, performance.GetProperty("measuredRuns").GetInt32());
        Assert.Equal(DeliveryBaseline.LongTaskRuns, performance.GetProperty("longTaskRuns").GetInt32());
        // 30 个样本的 P95 取升序第 29 项（零基 28），与 DeliveryBaseline.P95 一致。
        Assert.Equal(28, performance.GetProperty("p95IndexFromZero").GetInt32());
        Assert.Equal(performance.GetProperty("p95IndexFromZero").GetInt32() + 1,
            (int)Math.Ceiling(performance.GetProperty("measuredRuns").GetInt32() * 0.95));
        Assert.Equal("max", performance.GetProperty("longTaskAggregate").GetString());
    }

    [Fact]
    public void UnknownPackageFormatIsRejectedWhileLegacyPackagesLoadWithUpgradeNote()
    {
        var unsupported = Assert.Throws<ProjectException>(() => ProjectFormat.Parse("{\"format\":2}"));
        Assert.Contains("format=2", unsupported.Message);

        var malformed = Assert.Throws<ProjectException>(() => ProjectFormat.Parse("{\"format\":\"2\"}"));
        Assert.Contains("format 必须是数字", malformed.Message);

        // 旧工程缺 format 或写 0 仍可读，并明确提示已按 format=1 兼容，不改写原包内容。
        var legacy = ProjectFormat.Parse("{\"product\":\"Scada\"}");
        Assert.Equal(1, legacy.Format);
        Assert.Contains(legacy.CompatibilityUpgrades, note => note.Contains("缺少 format", StringComparison.Ordinal));
        var zero = ProjectFormat.Parse("{\"format\":0}");
        Assert.Equal(1, zero.Format);
        Assert.Contains(zero.CompatibilityUpgrades, note => note.Contains("format=0", StringComparison.Ordinal));

        var unknownSection = Assert.Throws<ProjectException>(() => ProjectFormat.Parse("{\"format\":1,\"sections\":{\"futureSection\":[]}}"));
        Assert.Contains("未知分区", unknownSection.Message);
    }

    private static string FixturePath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Scada.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "tests", "fixtures", "delivery", relative);
    }
}
