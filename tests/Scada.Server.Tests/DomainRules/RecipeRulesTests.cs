using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Server.Recipes.Dtos;
using Scada.Server.Recipes.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class RecipeRulesTests
{
    private static Dictionary<int, Tag> Tags => new()
    {
        [1] = new Tag { Id = 1, Kind = TagKind.Physical, Writable = true },
        [2] = new Tag { Id = 2, Kind = TagKind.Physical, Writable = true },
        [3] = new Tag { Id = 3, Kind = TagKind.Physical, Writable = true }
    };

    [Fact]
    public void ValidParametersPass()
    {
        var parameters = new List<RecipeParameter>
        {
            new() { Key = "speed", Name = "速度", TagId = 1, Min = 0, Max = 100, DefaultValue = 50 }
        };
        Assert.Null(RecipeRules.ValidateParameters(parameters, Tags));
    }

    [Fact]
    public void DuplicateKeysAndDuplicateTagsAreRejected()
    {
        var duplicateKey = new List<RecipeParameter>
        {
            new() { Key = "speed", Name = "速度", TagId = 1 },
            new() { Key = "speed", Name = "转速", TagId = 2 }
        };
        Assert.Contains("重复", RecipeRules.ValidateParameters(duplicateKey, Tags));

        var duplicateTag = new List<RecipeParameter>
        {
            new() { Key = "speed", Name = "速度", TagId = 1 },
            new() { Key = "rate", Name = "速率", TagId = 1 }
        };
        Assert.Contains("测点与其他参数重复", RecipeRules.ValidateParameters(duplicateTag, Tags));
    }

    [Fact]
    public void StagingRequiresApplyTagAndAllStagingBindings()
    {
        var missingApply = new List<RecipeParameter>
        {
            new() { Key = "speed", Name = "速度", TagId = 1, StagingTagId = 2 }
        };
        Assert.Contains("整组生效信号", RecipeRules.ValidateParameters(missingApply, Tags));

        var partial = new List<RecipeParameter>
        {
            new() { Key = "speed", Name = "速度", TagId = 1, StagingTagId = 2 },
            new() { Key = "rate", Name = "速率", TagId = 2 }
        };
        Assert.Contains("每个参数", RecipeRules.ValidateParameters(partial, Tags, 3));
    }

    [Fact]
    public void VerifyRulesRequireNoteForUncertainResult()
    {
        var download = new RecipeDownload { Status = RecipeDownloadStatus.PartiallyApplied };
        var results = new List<RecipeParameterResult>
        {
            new() { Key = "speed", Status = "done", ReadBack = 50 }
        };
        Assert.Null(RecipeRules.ValidateVerifyRequest(new RecipeVerifyRequest(RecipeVerifyResult.Matched, null), download, results));
        Assert.NotNull(RecipeRules.ValidateVerifyRequest(new RecipeVerifyRequest(RecipeVerifyResult.Unresolved, " "), download, results));

        results[0].ReadBack = null;
        Assert.NotNull(RecipeRules.ValidateVerifyRequest(new RecipeVerifyRequest(RecipeVerifyResult.Matched, null), download, results));
        Assert.Null(RecipeRules.ValidateVerifyRequest(new RecipeVerifyRequest(RecipeVerifyResult.Matched, "已现场确认"), download, results));
    }
}
