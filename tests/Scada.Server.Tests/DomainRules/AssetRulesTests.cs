using Scada.Core.Enums;
using Scada.Server.Assets.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class AssetRulesTests
{
    [Fact]
    public void RetiringAssetRequiresReason()
    {
        Assert.Equal("资产报废必须填写原因", AssetRules.RequireRetirementReason(true, " "));
        Assert.Null(AssetRules.RequireRetirementReason(true, "达到寿命"));
        Assert.Null(AssetRules.RequireRetirementReason(false, null));
    }

    [Fact]
    public void SparePartStockAdjustmentRequiresReasonAndNonNegativeStock()
    {
        var unchanged = AssetRules.ValidateSparePartAdjustment(10, 10, null);
        Assert.False(unchanged.StockChanged);
        Assert.Null(unchanged.Error);

        var missingReason = AssetRules.ValidateSparePartAdjustment(10, 12, " ");
        Assert.True(missingReason.StockChanged);
        Assert.Equal("调整库存须填写原因", missingReason.Error);

        var negative = AssetRules.ValidateSparePartAdjustment(10, -1, "盘点");
        Assert.Contains("非负", negative.Error);

        var valid = AssetRules.ValidateSparePartAdjustment(10, 12, "盘盈");
        Assert.True(valid.StockChanged);
        Assert.Null(valid.Error);
    }
}
