using System.Text.Json;
using System.Text.Json.Serialization;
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