using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Scada.Server.Localization;
using Scada.Server.Projects;

namespace Scada.Server.Tests;

/// <summary>
/// B3-08 多语言：文本目录稳定 ID 与字段路径、排除自然键/地址/表达式/脚本/单位、
/// Excel 文本单元格导出与导入校验、往返 1000 条零丢失、关键报警人工审核、未译回退源文、版本激活回退。
/// </summary>
public sealed class ProjectLocalizationTests
{
    private static ProjectPackage RichPackage()
    {
        return new ProjectPackage
        {
            Sections =
            {
                ["screens"] =
                [
                    new ProjectItem
                    {
                        Key = "主画面",
                        Data = new JsonObject
                        {
                            ["name"] = "主画面",
                            ["areaRef"] = "A区",
                            ["folderRef"] = null,
                            ["draft"] = new JsonObject
                            {
                                ["schemaVersion"] = 1,
                                ["nodes"] = new JsonArray(new JsonObject
                                {
                                    ["id"] = "btn-start", ["type"] = "button", ["x"] = 10, ["y"] = 20,
                                    ["text"] = "启动按钮", ["color"] = "#ffffff", ["unit"] = "kPa",
                                    ["address"] = "D100", ["expression"] = "#{启动} && #{允许}",
                                    ["script"] = "Stop();", ["action"] = new JsonObject { ["type"] = "none" }
                                })
                            }
                        }
                    }
                ],
                ["alarmRules"] =
                [
                    new ProjectItem
                    {
                        Key = "1#工位/真空度|low",
                        Data = new JsonObject
                        {
                            ["key"] = "low", ["tagRef"] = "1#工位/真空度", ["type"] = "Low", ["level"] = "Critical",
                            ["category"] = "Safety", ["consequence"] = "Severe",
                            ["message"] = "真空度低于下限 {device}", ["cause"] = "真空泵异常", ["action"] = "停机检查",
                            ["expression"] = "#{1} < 10"
                        }
                    },
                    new ProjectItem
                    {
                        Key = "1#工位/流量|low",
                        Data = new JsonObject
                        {
                            ["key"] = "flowLow", ["tagRef"] = "1#工位/流量", ["type"] = "Low", ["level"] = "Warning",
                            ["category"] = "Process", ["consequence"] = "Minor",
                            ["message"] = "流量偏低", ["cause"] = "管路泄漏", ["action"] = "检查管路"
                        }
                    }
                ],
                ["recipeTemplates"] =
                [
                    new ProjectItem
                    {
                        Key = "测试配方",
                        Data = new JsonObject
                        {
                            ["name"] = "测试配方", ["description"] = "模板内置工艺配方说明",
                            ["parameters"] = new JsonArray(new JsonObject
                            {
                                ["key"] = "vacuum", ["name"] = "目标真空度", ["tagRef"] = "1#工位/真空度",
                                ["unit"] = "kPa", ["min"] = 0, ["max"] = 60
                            }),
                            ["recipes"] = new JsonArray(new JsonObject
                            {
                                ["name"] = "标准模式", ["description"] = "常规吸力档位测试",
                                ["values"] = new JsonArray(new JsonObject { ["key"] = "vacuum", ["value"] = 40 })
                            })
                        }
                    }
                ]
            }
        };
    }

    private static ProjectPackage AlarmPackage(int count, bool critical = false, bool includeCauseAction = false)
    {
        var rules = new List<ProjectItem>();
        for (var i = 0; i < count; i++)
        {
            var message = i == 0 ? "=源文公式文本" : $"报警信息 {i}";
            var data = new JsonObject
            {
                ["key"] = $"r{i}", ["tagRef"] = "设备/测点", ["type"] = "High",
                ["level"] = critical ? "Critical" : "Warning",
                ["category"] = critical ? "Safety" : "Process",
                ["consequence"] = critical ? "Severe" : "Minor",
                ["message"] = message
            };
            if (includeCauseAction)
            {
                data["cause"] = $"原因 {i}";
                data["action"] = $"处置 {i}";
            }
            rules.Add(new ProjectItem { Key = $"设备/测点|r{i}", Data = data });
        }
        return new ProjectPackage { Sections = { ["alarmRules"] = rules } };
    }

    private static JsonElement Json(ProjectPackage package) => JsonSerializer.SerializeToElement(package, ProjectFormat.Json);

    [Fact]
    public void Catalog_ExtractsStableIdsAndFieldPaths_ExcludingKeysAddressesExpressionsScriptsAndUnits()
    {
        var catalog = ProjectTextCatalog.Build(RichPackage());
        Assert.Equal(catalog.Entries.Count, catalog.Summary.Total);
        Assert.True(catalog.CatalogSha256.Length == 64);

        var screenText = catalog.Entries.Single(x => x.Section == "screens" && x.FieldPath == "draft.nodes[0].text");
        Assert.Equal("启动按钮", screenText.SourceText);
        var criticalMessage = catalog.Entries.Single(x => x.Section == "alarmRules" && x.ObjectKey == "1#工位/真空度|low" && x.FieldPath == "message");
        Assert.True(criticalMessage.Critical);
        Assert.Equal("真空度低于下限 {device}", criticalMessage.SourceText);
        Assert.False(catalog.Entries.Single(x => x.ObjectKey == "1#工位/流量|low" && x.FieldPath == "message").Critical);
        Assert.Contains(catalog.Entries, x => x.Section == "alarmRules" && x.FieldPath == "cause" && x.SourceText == "真空泵异常");
        Assert.Contains(catalog.Entries, x => x.Section == "alarmRules" && x.FieldPath == "action" && x.SourceText == "停机检查");
        Assert.Contains(catalog.Entries, x => x.Section == "recipeTemplates" && x.FieldPath == "description" && x.SourceText == "模板内置工艺配方说明");
        Assert.Contains(catalog.Entries, x => x.Section == "recipeTemplates" && x.FieldPath == "parameters[0].name" && x.SourceText == "目标真空度");
        Assert.Contains(catalog.Entries, x => x.Section == "recipeTemplates" && x.FieldPath == "recipes[0].description" && x.SourceText == "常规吸力档位测试");

        // 自然键/地址/表达式/脚本/单位/配色/配方对象名不进入目录。
        Assert.All(catalog.Entries, x => Assert.NotEqual("主画面", x.SourceText));
        var excludedLeaf = new HashSet<string> { "name", "key", "unit", "address", "expression", "script" };
        Assert.DoesNotContain(catalog.Entries, x => x.FieldPath is "name" or "key" or "unit" or "address" or "expression" or "script"
            || x.FieldPath.EndsWith(".key", StringComparison.Ordinal) || x.FieldPath.EndsWith(".unit", StringComparison.Ordinal)
            || x.FieldPath.EndsWith(".address", StringComparison.Ordinal) || x.FieldPath.EndsWith(".expression", StringComparison.Ordinal)
            || x.FieldPath.EndsWith(".script", StringComparison.Ordinal));
        Assert.DoesNotContain(catalog.Entries, x => x.SourceText is "kPa" or "D100" or "Stop();" or "#{启动} && #{允许}"
            || x.SourceText.Contains("#{", StringComparison.Ordinal) || x.SourceText == "标准模式" || x.SourceText == "测试配方");
        Assert.All(catalog.Entries, x => Assert.Matches("^T-[0-9A-F]{16}$", x.TextId));

        // 同一路径重复提取 ID 稳定；源文变化不改变 ID（字段路径定位）。
        var again = ProjectTextCatalog.Build(RichPackage());
        Assert.Equal(catalog.Entries.Select(x => x.TextId), again.Entries.Select(x => x.TextId));
        var changed = RichPackage();
        changed.Section("screens")[0].Data["draft"]!["nodes"]![0]!["text"] = "紧急停止";
        var changedCatalog = ProjectTextCatalog.Build(changed);
        Assert.Equal(screenText.TextId, changedCatalog.Entries.Single(x => x.FieldPath == "draft.nodes[0].text").TextId);
        Assert.NotEqual(catalog.CatalogSha256, changedCatalog.CatalogSha256);
    }

    [Fact]
    public async Task ExcelRoundTrip_1000EntriesZeroLoss_TextCellsAndRuntimeTranslations()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        var service = site.Services.GetRequiredService<ProjectLocalizationService>();
        var package = AlarmPackage(1000);
        var packageJson = Json(package);
        var catalog = ProjectTextCatalog.Build(package);
        Assert.Equal(1000, catalog.Entries.Count);

        var exported = await service.ExportXlsxAsync("en-US", packageJson, "admin", CancellationToken.None);
        Assert.NotEmpty(exported.Bytes);
        Assert.Equal(catalog.CatalogSha256, exported.CatalogSha256);

        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var stream = new MemoryStream(exported.Bytes))
        using (var workbook = new XLWorkbook(stream))
        {
            var sheet = workbook.Worksheet("Translations");
            Assert.Equal(1001, sheet.LastRowUsed()!.RowNumber());
            for (var row = 2; row <= sheet.LastRowUsed()!.RowNumber(); row++)
            {
                var sourceCell = sheet.Cell(row, 6);
                if (row == 2)
                {
                    // 以 = 开头的源文仍存为文本单元格，不会被电子表格当公式执行。
                    Assert.False(sourceCell.HasFormula);
                    Assert.Equal(XLDataType.Text, sourceCell.Value.Type);
                    Assert.Equal("=源文公式文本", sourceCell.GetString());
                }
                var textId = sheet.Cell(row, 1).GetString();
                var source = sourceCell.GetString();
                var translation = "EN " + row + " " + source;
                expected[textId] = translation;
                var cell = sheet.Cell(row, 7);
                cell.SetValue(translation);
            }
            using var modified = new MemoryStream();
            workbook.SaveAs(modified);
            var preview = await service.PreviewImportAsync(new ProjectLocalizationImportRequest(
                "en-US", "roundtrip.xlsx", Convert.ToBase64String(modified.ToArray()), null, "1000 条往返", packageJson), "admin", CancellationToken.None);
            Assert.True(preview.Ready, string.Join("；", preview.Errors));
            Assert.NotNull(preview.DraftVersionId);
            Assert.Equal(1000, preview.TotalRows);
            Assert.Equal(1000, preview.CatalogTotal);
            Assert.Equal(0, preview.MissingFromImport);
            Assert.Equal(0, preview.FlaggedRows);
            Assert.Equal(0, preview.Untranslated);
            Assert.Equal(1000, preview.Rows.Count(x => !x.Flagged && x.Translated));
            Assert.All(preview.Rows, row => Assert.Equal(expected[row.TextId], row.Translation));

            var published = await service.PublishAsync(preview.DraftVersionId!.Value,
                new ProjectLocalizationPublishRequest(null, "往返发布", packageJson), "admin", CancellationToken.None);
            Assert.Equal("published", published.Status);
            Assert.Equal(1000, published.Summary.Translated);
            Assert.Equal(0, published.Summary.Untranslated);

            var runtime = await service.GetRuntimeAsync("en-US", packageJson, "admin", CancellationToken.None);
            Assert.Equal(published.Id, runtime.ActiveVersionId);
            Assert.Equal(1000, runtime.Entries.Count);
            Assert.Equal(1000, runtime.Translated);
            Assert.Equal(0, runtime.FallbackToSource);
            Assert.All(runtime.Entries, entry =>
            {
                Assert.False(entry.FallbackToSource);
                Assert.Equal(expected[entry.TextId], entry.EffectiveText);
                Assert.Equal(entry.Translation, entry.EffectiveText);
            });
        }
    }

    [Fact]
    public async Task CriticalAlarmReview_FormulaAndPlaceholderValidation_UntranslatedFallback_VersionsAndRollback()
    {
        await using var site = new AuthorizationTests.Site();
        await site.InitializeAsync();
        using var admin = await site.ClientAsync("admin");
        var package = new ProjectPackage
        {
            Sections =
            {
                ["alarmRules"] =
                [
                    new ProjectItem
                    {
                        Key = "1#工位/真空度|low",
                        Data = new JsonObject
                        {
                            ["key"] = "low", ["tagRef"] = "1#工位/真空度", ["type"] = "Low", ["level"] = "Critical",
                            ["category"] = "Safety", ["consequence"] = "Severe", ["message"] = "真空度低于下限 {device}"
                        }
                    },
                    new ProjectItem
                    {
                        Key = "1#工位/流量|low",
                        Data = new JsonObject
                        {
                            ["key"] = "flowLow", ["tagRef"] = "1#工位/流量", ["type"] = "Low", ["level"] = "Warning",
                            ["message"] = "流量偏低"
                        }
                    }
                ]
            }
        };
        var packageJson = Json(package);

        async Task<JsonElement> Ok(HttpResponseMessage response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        var catalog = await Ok(await admin.PostAsJsonAsync("/api/project-localization/catalog", new { package = packageJson }));
        var entries = catalog.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(2, entries.Count);
        var critical = entries.Single(x => x.GetProperty("critical").GetBoolean());
        var warning = entries.Single(x => !x.GetProperty("critical").GetBoolean());
        var criticalId = critical.GetProperty("textId").GetString()!;
        var warningId = warning.GetProperty("textId").GetString()!;
        Assert.Equal("真空度低于下限 {device}", critical.GetProperty("sourceText").GetString());

        // 导入校验：重复键、失效键、源文变化、占位符不一致、公式型译文、公式单元格逐项被拒且不生成草稿。
        var invalidRows = new object[]
        {
            new { textId = criticalId, sourceText = "真空度低于下限 {device}", translation = "Vacuum low" },
            new { textId = criticalId, sourceText = "真空度低于下限 {device}", translation = "Vacuum low {device}" },
            new { textId = "T-0000000000000000", sourceText = "x", translation = "Stale" },
            new { textId = warningId, sourceText = "旧源文", translation = "Flow low" },
            new { textId = warningId, sourceText = "流量偏低", translation = "=1+1" }
        };
        var invalid = await Ok(await admin.PostAsJsonAsync("/api/project-localization/import/preview", new
        {
            locale = "en-US", rows = invalidRows, package = packageJson
        }));
        Assert.False(invalid.GetProperty("ready").GetBoolean());
        Assert.Equal(JsonValueKind.Null, invalid.GetProperty("draftVersionId").ValueKind);
        var invalidRowsOut = invalid.GetProperty("rows").EnumerateArray().ToList();
        Assert.All(invalidRowsOut, row => Assert.True(row.GetProperty("flagged").GetBoolean()));
        var issues = invalidRowsOut.SelectMany(x => x.GetProperty("issues").EnumerateArray().Select(i => i.GetString())).ToHashSet();
        Assert.Contains("duplicate-key", issues);
        Assert.Contains("stale-key", issues);
        Assert.Contains("source-changed", issues);
        Assert.Contains("placeholder-mismatch", issues);
        Assert.Contains("formula", issues);

        // Excel 公式单元格导入同样被拒绝：译文列写入公式后另存。
        using (var book = new XLWorkbook())
        {
            var sheet = book.Worksheets.Add("Translations");
            sheet.Cell(1, 1).SetValue("TextId");
            sheet.Cell(1, 2).SetValue("SourceText");
            sheet.Cell(1, 3).SetValue("Translation");
            sheet.Cell(2, 1).SetValue(warningId);
            sheet.Cell(2, 2).SetValue("流量偏低");
            sheet.Cell(2, 3).FormulaA1 = "1+1";
            using var ms = new MemoryStream();
            book.SaveAs(ms);
            var formulaPreview = await Ok(await admin.PostAsJsonAsync("/api/project-localization/import/preview", new
            {
                locale = "en-US", fileName = "formula.xlsx", fileBase64 = Convert.ToBase64String(ms.ToArray()), package = packageJson
            }));
            Assert.False(formulaPreview.GetProperty("ready").GetBoolean());
            var flagged = formulaPreview.GetProperty("rows").EnumerateArray().Single();
            Assert.Contains("formula", flagged.GetProperty("issues").EnumerateArray().Select(x => x.GetString()));
        }

        // 合法导入：关键报警译文保留占位符；普通报警留空（未译），预览就绪生成草稿。
        var validRows = new object[]
        {
            new { textId = criticalId, sourceText = "真空度低于下限 {device}", translation = "Vacuum is below lower limit {device}" },
            new { textId = warningId, sourceText = "流量偏低", translation = "" }
        };
        var preview = await Ok(await admin.PostAsJsonAsync("/api/project-localization/import/preview", new
        {
            locale = "en-US", rows = validRows, note = "首次译文", package = packageJson
        }));
        Assert.True(preview.GetProperty("ready").GetBoolean());
        Assert.Equal(1, preview.GetProperty("untranslated").GetInt32());
        Assert.Equal(1, preview.GetProperty("critical").GetInt32());
        Assert.Equal(1, preview.GetProperty("criticalUnreviewed").GetInt32());
        var draftId = preview.GetProperty("draftVersionId").GetInt32();

        // 草稿不能直接启用；关键报警未人工审核前不能发布。
        var draftActivate = await admin.PostAsJsonAsync($"/api/project-localization/versions/{draftId}/activate", new { });
        Assert.Equal(HttpStatusCode.BadRequest, draftActivate.StatusCode);
        var blockedPublish = await admin.PostAsJsonAsync($"/api/project-localization/versions/{draftId}/publish", new { package = packageJson });
        Assert.Equal(HttpStatusCode.BadRequest, blockedPublish.StatusCode);
        Assert.Contains("关键报警", await blockedPublish.Content.ReadAsStringAsync());

        var published1 = await Ok(await admin.PostAsJsonAsync($"/api/project-localization/versions/{draftId}/publish", new
        {
            reviewedTextIds = new[] { criticalId }, note = "关键报警已人工审核", package = packageJson
        }));
        Assert.Equal("published", published1.GetProperty("status").GetString());
        Assert.Equal(0, published1.GetProperty("summary").GetProperty("criticalUnreviewed").GetInt32());
        Assert.Contains(criticalId, published1.GetProperty("reviewedTextIds").EnumerateArray().Select(x => x.GetString()));

        var repeatPublish = await admin.PostAsJsonAsync($"/api/project-localization/versions/{draftId}/publish", new { reviewedTextIds = new[] { criticalId }, package = packageJson });
        Assert.Equal(HttpStatusCode.Conflict, repeatPublish.StatusCode);

        var runtime1 = await Ok(await admin.PostAsJsonAsync("/api/project-localization/runtime", new { locale = "en-US", package = packageJson }));
        Assert.Equal(published1.GetProperty("id").GetInt32(), runtime1.GetProperty("activeVersionId").GetInt32());
        var runtimeEntries = runtime1.GetProperty("entries").EnumerateArray().ToList();
        var criticalRuntime = runtimeEntries.Single(x => x.GetProperty("textId").GetString() == criticalId);
        Assert.Equal("Vacuum is below lower limit {device}", criticalRuntime.GetProperty("effectiveText").GetString());
        Assert.False(criticalRuntime.GetProperty("fallbackToSource").GetBoolean());
        var warningRuntime = runtimeEntries.Single(x => x.GetProperty("textId").GetString() == warningId);
        Assert.Equal("流量偏低", warningRuntime.GetProperty("effectiveText").GetString());
        Assert.True(warningRuntime.GetProperty("fallbackToSource").GetBoolean());

        // 第二版：两条都翻译并发布；激活回退到第一版后只切换语言资源指针，普通报警回退源文。
        var preview2 = await Ok(await admin.PostAsJsonAsync("/api/project-localization/import/preview", new
        {
            locale = "en-US",
            rows = new object[]
            {
                new { textId = criticalId, sourceText = "真空度低于下限 {device}", translation = "Low vacuum at {device}!" },
                new { textId = warningId, sourceText = "流量偏低", translation = "Low flow" }
            },
            package = packageJson
        }));
        Assert.True(preview2.GetProperty("ready").GetBoolean());
        var draft2 = preview2.GetProperty("draftVersionId").GetInt32();
        var published2 = await Ok(await admin.PostAsJsonAsync($"/api/project-localization/versions/{draft2}/publish", new
        {
            reviewedTextIds = new[] { criticalId }, package = packageJson
        }));
        Assert.Equal(2, published2.GetProperty("version").GetInt32());
        var runtime2 = await Ok(await admin.PostAsJsonAsync("/api/project-localization/runtime", new { locale = "en-US", package = packageJson }));
        Assert.All(runtime2.GetProperty("entries").EnumerateArray(), e => Assert.False(e.GetProperty("fallbackToSource").GetBoolean()));

        // 另一语言资源版本不受 en-US 回退影响。
        var previewFr = await Ok(await admin.PostAsJsonAsync("/api/project-localization/import/preview", new
        {
            locale = "fr-FR",
            rows = new object[]
            {
                new { textId = criticalId, sourceText = "真空度低于下限 {device}", translation = "Vide trop bas {device}" },
                new { textId = warningId, sourceText = "流量偏低", translation = "Debit faible" }
            },
            package = packageJson
        }));
        Assert.True(previewFr.GetProperty("ready").GetBoolean());
        var publishedFr = await Ok(await admin.PostAsJsonAsync($"/api/project-localization/versions/{previewFr.GetProperty("draftVersionId").GetInt32()}/publish", new
        { reviewedTextIds = new[] { criticalId }, package = packageJson }));
        Assert.Equal("fr-FR", publishedFr.GetProperty("locale").GetString());

        var rolledBack = await Ok(await admin.PostAsJsonAsync($"/api/project-localization/versions/{draftId}/activate", new { }));
        Assert.Equal("published", rolledBack.GetProperty("status").GetString());
        var runtime3 = await Ok(await admin.PostAsJsonAsync("/api/project-localization/runtime", new { locale = "en-US", package = packageJson }));
        Assert.Equal(draftId, runtime3.GetProperty("activeVersionId").GetInt32());
        var warn3 = runtime3.GetProperty("entries").EnumerateArray().Single(x => x.GetProperty("textId").GetString() == warningId);
        Assert.True(warn3.GetProperty("fallbackToSource").GetBoolean());
        Assert.Equal("流量偏低", warn3.GetProperty("effectiveText").GetString());

        var runtimeFr = await Ok(await admin.PostAsJsonAsync("/api/project-localization/runtime", new { locale = "fr-FR", package = packageJson }));
        Assert.Equal(publishedFr.GetProperty("id").GetInt32(), runtimeFr.GetProperty("activeVersionId").GetInt32());
        Assert.All(runtimeFr.GetProperty("entries").EnumerateArray(), e => Assert.False(e.GetProperty("fallbackToSource").GetBoolean()));

        var versions = await Ok(await admin.GetAsync("/api/project-localization/versions?locale=en-US"));
        Assert.Contains(versions.EnumerateArray(), v => v.GetProperty("id").GetInt32() == draftId && v.GetProperty("status").GetString() == "published");
        Assert.Contains(versions.EnumerateArray(), v => v.GetProperty("id").GetInt32() == draft2 && v.GetProperty("status").GetString() == "retired");

        // 预览后工程文本目录变化（源文改变）不能再发布该草稿。
        var preview3 = await Ok(await admin.PostAsJsonAsync("/api/project-localization/import/preview", new
        {
            locale = "en-US",
            rows = new object[] { new { textId = warningId, sourceText = "流量偏低", translation = "Low flow 3" } },
            package = packageJson
        }));
        var changedPackage = JsonSerializer.Deserialize<ProjectPackage>(JsonSerializer.Serialize(package, ProjectFormat.Json), ProjectFormat.Json)!;
        changedPackage.Section("alarmRules")[1].Data["message"] = "流量非常低";
        var changedJson = Json(changedPackage);
        var stalePublish = await admin.PostAsJsonAsync($"/api/project-localization/versions/{preview3.GetProperty("draftVersionId").GetInt32()}/publish", new
        { package = changedJson });
        Assert.Equal(HttpStatusCode.Conflict, stalePublish.StatusCode);
        Assert.Contains("文本目录已变化", await stalePublish.Content.ReadAsStringAsync());

        // 非全局配置账号无权访问文本目录与导入接口。
        using var operatorClient = await site.ClientAsync("opA");
        using var areaConfigurator = await site.ClientAsync("cfgA");
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/project-localization/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await areaConfigurator.PostAsJsonAsync("/api/project-localization/import/preview", new { locale = "en-US" })).StatusCode);
    }
}
