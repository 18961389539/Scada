using System.Text.Json;
using System.Text.Json.Nodes;
using Scada.Core.Models;

namespace Scada.Core.Tests;

public sealed class ScreenDocumentMigrationTests
{
    [Fact]
    public void EmbeddedJsonSchemaDescribesCurrentDocumentAndAllRegisteredNodeTypes()
    {
        var schema = JsonNode.Parse(ScreenDocumentSchema.Json)!.AsObject();

        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schema["$schema"]!.GetValue<string>());
        var required = schema["required"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
        Assert.Contains("schemaVersion", required);
        Assert.Contains("nodes", required);
        Assert.Equal(1, schema["properties"]!["schemaVersion"]!["const"]!.GetValue<int>());
        var node = schema["$defs"]!["node"]!.AsObject();
        var nodeRequired = node["required"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
        Assert.Contains("id", nodeRequired);
        Assert.Contains("type", nodeRequired);
        Assert.Contains("action", nodeRequired);
        Assert.Contains("tagId", nodeRequired);
        var nodeProperties = node["properties"]!.AsObject();
        foreach (var field in new[] { "bind", "tagBinds", "tags", "states", "opacity", "scaleRule", "chartOptions" })
            Assert.True(nodeProperties.ContainsKey(field), $"schema missing node field {field}");
        var types = node["properties"]!["type"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.True(types.SetEquals(ScreenNodeRegistry.Types));
    }

    [Fact]
    public void LegacyJsonWithoutVersionMigratesToV1WithCanvasNodeAndActionDefaults()
    {
        const string legacy = """
            {
              "width": 800,
              "nodes": [
                { "id": "legacy-button", "type": "button", "x": 12, "y": 24, "text": "启动" }
              ]
            }
            """;

        Assert.True(ScreenDocumentCodec.TryParse(legacy, true, out var document, out var migration, out var error), error);
        Assert.Equal(0, migration.FromVersion);
        Assert.Equal(1, migration.ToVersion);
        Assert.True(migration.Changed);
        Assert.Contains(migration.Steps, step => step.Contains("schemaVersion", StringComparison.Ordinal));
        Assert.Equal(1, document!.SchemaVersion);
        Assert.Equal(720, document.Height);
        Assert.Equal("#101b2d", document.Background);
        var node = Assert.Single(document.Nodes);
        Assert.Equal(120, node.Width);
        Assert.Equal(80, node.Height);
        Assert.Equal("#7394b8", node.Color);
        Assert.Equal("#34d399", node.ActiveColor);
        Assert.NotNull(node.Action);
        Assert.Equal("none", node.Action.Type);
        Assert.Equal(0, node.Action.Value);
    }

    [Fact]
    public void PublishParsingRejectsMissingNodesAndFutureSchemaVersions()
    {
        Assert.False(ScreenDocumentCodec.TryParse(
            """{"schemaVersion":1,"width":800,"height":600,"background":"#101b2d"}""",
            true, out _, out _, out var missing));
        Assert.Contains("nodes", missing!, StringComparison.Ordinal);

        Assert.False(ScreenDocumentCodec.TryParse(
            """{"schemaVersion":2,"width":800,"height":600,"background":"#101b2d","nodes":[]}""",
            true, out _, out _, out var future));
        Assert.Contains("高于当前支持版本", future!, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitZeroVersionMigratesAndSerializedV1PassesEmbeddedSchema()
    {
        const string legacy = """
            {
              "schemaVersion": 0,
              "nodes": [{ "id": "legacy-text", "type": "text", "x": 10, "y": 20 }]
            }
            """;

        Assert.True(ScreenDocumentCodec.TryParse(legacy, true, out var migrated, out var migration, out var error), error);
        Assert.Equal(0, migration.FromVersion);
        Assert.Equal(1, migration.ToVersion);
        Assert.Equal(1, migrated!.SchemaVersion);
        Assert.Equal(1, JsonNode.Parse(ScreenDocumentCodec.Serialize(migrated))!["schemaVersion"]!.GetValue<int>());

        var serialized = ScreenDocumentCodec.Serialize(new ScreenDocument
        {
            Nodes =
            [
                new ScreenNode
                {
                    Id = "node-1", Type = "selector", Action = new() { Type = "command", TagId = 1, Value = 1 },
                    States = [new(0, "Off", "#6b7580"), new(1, "On", "#34d399")], Opacity = 1, ScaleRule = "proportional"
                }
            ]
        });
        var violations = ScreenDocumentSchemaValidator.ValidateJson(serialized);
        Assert.Empty(violations);
    }

    [Fact]
    public void V1SchemaValidationReportsJsonPathsForRequiredAndTypeErrors()
    {
        var valid = ScreenDocumentCodec.Serialize(new ScreenDocument
        {
            Nodes = [new ScreenNode { Id = "node-1", Type = "text", Text = "ok" }]
        });

        var missingColor = JsonNode.Parse(valid)!.AsObject();
        missingColor["nodes"]!.AsArray()[0]!.AsObject().Remove("color");
        Assert.False(ScreenDocumentCodec.TryParse(missingColor.ToJsonString(), true, out _, out _, out var missingError));
        Assert.Contains("$.nodes[0].color", missingError!, StringComparison.Ordinal);

        var wrongType = JsonNode.Parse(valid)!.AsObject();
        wrongType["nodes"]!.AsArray()[0]!.AsObject()["decimals"] = "one";
        Assert.False(ScreenDocumentCodec.TryParse(wrongType.ToJsonString(), true, out _, out _, out var typeError));
        Assert.Contains("$.nodes[0].decimals", typeError!, StringComparison.Ordinal);
        Assert.Contains("integer", typeError!, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadModeKeepsMinimalLegacyV1DocumentsReadableWhilePublishModeRejectsThem()
    {
        const string minimal = """
            {"schemaVersion":1,"nodes":[{"id":"legacy","type":"value","x":20,"y":20}]}
            """;

        Assert.True(ScreenDocumentCodec.TryParse(minimal, false, out var document, out _, out var error), error);
        Assert.Equal(1200, document!.Width);
        Assert.Equal(720, document.Height);
        Assert.Equal(120, Assert.Single(document.Nodes).Width);

        Assert.False(ScreenDocumentCodec.TryParse(minimal, true, out _, out _, out var publishError));
        Assert.Contains("$.width", publishError!, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishedDocumentWithExpandedTemplateNodeIdPassesSchema()
    {
        var published = ScreenDocumentCodec.Serialize(new ScreenDocument
        {
            Nodes = [new ScreenNode { Id = "frame--inner", Type = "text", Text = "模板内部图元" }]
        });

        Assert.True(ScreenDocumentCodec.TryParse(published, true, out var parsed, out _, out var error), error);
        Assert.Equal("frame--inner", Assert.Single(parsed!.Nodes).Id);
    }

    [Fact]
    public void PublishModeAcceptsHistoricalPascalCaseDocuments()
    {
        // 早期测试/导入数据使用默认 PascalCase 属性名，发布校验不能因此把完整文档判为缺失必填项。
        var legacyCasing = JsonSerializer.Serialize(new ScreenDocument
        {
            Nodes = [new ScreenNode { Id = "legacy-case", Type = "text", Text = "历史字段大小写" }]
        });

        Assert.True(ScreenDocumentCodec.TryParse(legacyCasing, true, out var document, out _, out var error), error);
        Assert.Equal("legacy-case", Assert.Single(document!.Nodes).Id);
    }

    [Fact]
    public void TypedV0DraftMigratesInPlaceOnlyOnce()
    {
        var document = new ScreenDocument
        {
            SchemaVersion = 0,
            Width = 0,
            Height = 0,
            Background = null!,
            Nodes = null!,
        };

        var migration = ScreenDocumentCodec.Migrate(document);

        Assert.True(migration.Changed);
        Assert.Equal(1, document.SchemaVersion);
        Assert.Equal(1200, document.Width);
        Assert.Equal(720, document.Height);
        Assert.Equal("#101b2d", document.Background);
        Assert.NotNull(document.Nodes);
        Assert.False(ScreenDocumentCodec.Migrate(document).Changed);
    }

    [Fact]
    public void LegacyObjectTemplateMigratesRootAndEmbeddedPanel()
    {
        const string legacy = """
            {
              "panel": { "nodes": [{ "id": "status", "type": "text", "x": 10, "y": 10, "text": "状态" }] }
            }
            """;

        Assert.True(ObjectTemplateCodec.TryParse(legacy, out var template, out var migration, out var error), error);
        Assert.Equal(0, migration.FromVersion);
        Assert.Equal(1, migration.ToVersion);
        Assert.True(migration.Changed);
        Assert.Equal(1, template!.SchemaVersion);
        Assert.Equal(1, template.Panel.SchemaVersion);
        Assert.Equal(720, template.Panel.Height);
        var node = Assert.Single(template.Panel.Nodes);
        Assert.Equal("none", node.Action.Type);
        Assert.Equal("#7394b8", node.Color);
        Assert.NotNull(template.Tags);
        Assert.NotNull(template.Alarms);
        Assert.NotNull(template.Bindings);
        Assert.NotNull(template.ActionBindings);

        var roundTrip = ObjectTemplateCodec.Parse(ObjectTemplateJson.Write(template));
        Assert.Equal(1, roundTrip.SchemaVersion);
        Assert.Equal(1, roundTrip.Panel.SchemaVersion);
    }
}
