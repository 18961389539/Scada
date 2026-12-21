using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Core.Tests;

public sealed class ValueModelTests
{
    [Fact]
    public void TagValueKeepsLegacyDefaultsAndCarriesExplanationFields()
    {
        var legacy = new TagValue(1, 12.5, TagQuality.Good, 1000);
        Assert.Null(legacy.DataType);
        Assert.Null(legacy.Unit);
        Assert.Null(legacy.Source);
        Assert.Null(legacy.Sequence);
        Assert.False(legacy.IsText);

        var full = new TagValue(2, 7, TagQuality.Good, 2000, 1990, null, 3, null, false,
            TagDataType.Float, "MPa", "device:9", 42);
        Assert.Equal(TagDataType.Float, full.DataType);
        Assert.Equal("MPa", full.Unit);
        Assert.Equal("device:9", full.Source);
        Assert.Equal(42, full.Sequence);
    }

    [Fact]
    public void TagValueSerializesExplanationFieldsInCamelCase()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };
        var json = JsonSerializer.Serialize(
            new TagValue(2, 7, TagQuality.Good, 2000, DataType: TagDataType.Float, Unit: "MPa", Source: "device:9", Sequence: 42),
            options);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("Float", root.GetProperty("dataType").GetString());
        Assert.Equal("MPa", root.GetProperty("unit").GetString());
        Assert.Equal("device:9", root.GetProperty("source").GetString());
        Assert.Equal(42, root.GetProperty("sequence").GetInt64());
    }

    [Fact]
    public void LegacyJsonWithoutGenerationDeserializesAndNewFieldRoundTrips()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };
        const string legacyJson = """{"tagId":2,"value":7,"quality":"Good","ts":2000,"dataType":"Float","unit":"MPa","source":"device:9","sequence":42}""";
        var legacy = JsonSerializer.Deserialize<TagValue>(legacyJson, options)!;
        Assert.Equal(2, legacy.TagId);
        Assert.Equal(TagQuality.Good, legacy.Quality);
        Assert.Equal("device:9", legacy.Source);
        Assert.Equal(42, legacy.Sequence);
        Assert.Null(legacy.SourceGeneration);

        var json = JsonSerializer.Serialize(new TagValue(2, 7, TagQuality.Good, 2000,
            DataType: TagDataType.Float, Unit: "MPa", Source: "device:9", Sequence: 42, SourceGeneration: 903), options);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(903, document.RootElement.GetProperty("sourceGeneration").GetInt64());
    }

    [Fact]
    public void SourceGenerationIsStrictlyIncreasing()
    {
        var first = SourceGeneration.Next();
        var second = SourceGeneration.Next();
        Assert.True(second > first);
    }

    [Fact]
    public void FactoryFillsIdentityFieldsForEveryProducerAndUncertainKeepsSource()
    {
        var tag = new Tag { Id = 5, DeviceId = 3, DataType = TagDataType.Float, Unit = "MPa", CalculationRevision = 4 };

        var device = TagValueFactory.DevicePoint(tag, 3, 900, 1, 1.5, TagQuality.Good, 1000, sourceTs: 900);
        Assert.Equal(TagDataType.Float, device.DataType);
        Assert.Equal("MPa", device.Unit);
        Assert.Equal("device:3", device.Source);
        Assert.Equal(900, device.SourceGeneration);
        Assert.Equal(1, device.Sequence);
        Assert.Equal(4, device.DefinitionRevision);

        var readBack = TagValueFactory.ReadBack(tag, 3, 900, 2, 1.6, TagQuality.Good, 1100, sourceTs: 950);
        Assert.Equal("device:3", readBack.Source);
        Assert.Equal(900, readBack.SourceGeneration);
        Assert.Equal(2, readBack.Sequence);

        var calculated = TagValueFactory.CalculatedPoint(tag, 901, 3, 2.5, TagQuality.Good, 2000, sourceTs: 1500, simulated: true);
        Assert.Equal("calc-tag:5", calculated.Source);
        Assert.Equal(901, calculated.SourceGeneration);
        Assert.Equal(3, calculated.Sequence);
        Assert.Equal(TagDataType.Float, calculated.DataType);
        Assert.True(calculated.Simulated);

        var job = TagValueFactory.CalcJobOutput(7, 12, 902, 4, 4.5, TagQuality.Good, 3000);
        Assert.Equal("calc:12", job.Source);
        Assert.Equal(902, job.SourceGeneration);
        Assert.Equal(4, job.Sequence);
        Assert.Equal(TagDataType.Float, job.DataType);

        // 质量异常仍保留来源、代次与序号，时间戳严格前进。
        var uncertain = TagValueFactory.Uncertain(device, tag, 3, 1000, "采集路径已切换");
        Assert.Equal(TagQuality.Uncertain, uncertain.Quality);
        Assert.Equal(1.5, uncertain.Value);
        Assert.Equal("采集路径已切换", uncertain.Error);
        Assert.Equal("device:3", uncertain.Source);
        Assert.Equal(900, uncertain.SourceGeneration);
        Assert.Equal(1, uncertain.Sequence);
        Assert.Equal(1001, uncertain.Ts);
    }

    [Fact]
    public void OrderingKeysOnSourceGenerationTagAndSequenceAndAllowsJumpedSequences()
    {
        var tag = new Tag { Id = 5, DataType = TagDataType.Float, Unit = "MPa" };
        var current = TagValueFactory.DevicePoint(tag, 3, 200, 2, 10, TagQuality.Good, 5000);

        // 上一代迟到值：时间和序号都更大也拒绝。
        var oldGeneration = TagValueFactory.DevicePoint(tag, 3, 100, 99, 99, TagQuality.Good, 9000);
        Assert.False(TagValueOrdering.ShouldAccept(current, oldGeneration));
        Assert.False(TagValueOrdering.IsSameSample(current, oldGeneration));

        // 重建后的新代次即使从低序号重新上报也接受。
        var newGeneration = TagValueFactory.DevicePoint(tag, 3, 300, 1, 20, TagQuality.Good, 4000);
        Assert.True(TagValueOrdering.ShouldAccept(current, newGeneration));

        // 同来源同代次序号跳号（2 → 10）合法，不代表丢数。
        var jumped = TagValueFactory.DevicePoint(tag, 3, 200, 10, 11, TagQuality.Good, 5100);
        Assert.True(TagValueOrdering.ShouldAccept(current, jumped));

        // 旧序号拒绝；完全相同的“来源＋代次＋测点＋序号”辨识为重复样本并拒绝覆盖。
        Assert.False(TagValueOrdering.ShouldAccept(current,
            TagValueFactory.DevicePoint(tag, 3, 200, 1, 9, TagQuality.Good, 6000)));
        var duplicate = TagValueFactory.DevicePoint(tag, 3, 200, 2, 10, TagQuality.Good, 5000);
        Assert.True(TagValueOrdering.IsSameSample(current, duplicate));
        Assert.False(TagValueOrdering.ShouldAccept(current, duplicate));
        // 同序号但采样时间更新（如质量标记推进一毫秒）可接受。
        Assert.True(TagValueOrdering.ShouldAccept(current,
            TagValueFactory.DevicePoint(tag, 3, 200, 2, 11, TagQuality.Uncertain, 5001)));

        // 来源不同的值只按采样时间比较；无来源的旧裸值保持旧覆盖语义。
        Assert.False(TagValueOrdering.ShouldAccept(current, new TagValue(5, 1, TagQuality.Good, 4000)));
        var legacy = new TagValue(5, 1, TagQuality.Good, 1000);
        Assert.True(TagValueOrdering.ShouldAccept(legacy, new TagValue(5, 2, TagQuality.Good, 1000)));
        // 旧版不带来源字段的报文之后，新代次/新字段样本按采样时间正常接替。
        Assert.True(TagValueOrdering.ShouldAccept(legacy,
            TagValueFactory.DevicePoint(tag, 3, 300, 1, 2, TagQuality.Good, 1100)));
    }

    [Fact]
    public void ScadaErrorCategoriesHaveStableNamesAndRetrySemantics()
    {
        Assert.Equal("communication", ScadaError.Communication("collector.timeout", "超时").CategoryName);
        Assert.Equal("configuration", ScadaError.Configuration("tag.name.empty", "名称不能为空").CategoryName);
        Assert.Equal("data_quality", ScadaError.DataQuality("quality.bad", "坏值").CategoryName);
        Assert.Equal("business", ScadaError.Business("area.duplicate", "重名").CategoryName);
        Assert.Equal("data_quality", ScadaError.NameOf(ScadaErrorCategory.DataQuality));
        Assert.True(ScadaError.Communication("collector.timeout", "超时").Retryable);
        Assert.False(ScadaError.Configuration("tag.name.empty", "名称不能为空").Retryable);
    }
}