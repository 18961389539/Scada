using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Server.Tests;

/// <summary>
/// P1-23 权限矩阵契约：不仅校验 PermissionMatrix 单元格，还按内置角色、区域授权、
/// 依赖测点、禁用用户和未知对象逐一验证 AccessContext 的实际判定结果。
/// </summary>
public sealed class PermissionRoleMatrixContractTests
{
    [Theory]
    [InlineData(UserRole.Viewer)]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Admin)]
    [InlineData(UserRole.None)]
    public void BuiltInRoleGrantsExactlyThePermissionMatrixCellsItOwns(UserRole role)
    {
        var permissions = Permissions.ForBuiltIn(role);
        var model = AccessModel.Build(
            [(1, 100)],
            [(1, TagKind.Physical, (int?)1, (int?)null)],
            [],
            [(1, role, true)],
            [],
            builtAt: 1);
        var access = model.For(1);

        foreach (var resource in Enum.GetValues<AccessResource>())
        foreach (var action in Enum.GetValues<AccessAction>())
        {
            var cell = PermissionMatrix.Require(resource, action);
            var expected = (permissions & cell.Permission) == cell.Permission;
            Assert.Equal(expected, access.HasAny(cell.Permission));
            Assert.Equal(expected, access.HasGlobal(cell.Permission));
            Assert.Equal(expected, access.Allows(resource, action));
            Assert.Equal(expected, access.Allows(resource, action, areaId: 100));
            Assert.Equal(expected, access.Allows(resource, action, areaId: 999));
            Assert.Equal(expected, access.AllowsTag(resource, action, tagId: 1));
            Assert.Equal(expected, access.AllowsDevice(resource, action, deviceId: 1));
        }
    }

    [Fact]
    public void ViewerOperatorAdminAndNoneProduceTheExpectedPermissionBits()
    {
        Assert.Equal(Permission.View, Permissions.ForBuiltIn(UserRole.Viewer));
        Assert.Equal(Permission.View | Permission.Control | Permission.AckAlarm,
            Permissions.ForBuiltIn(UserRole.Operator));
        Assert.Equal(Permission.All, Permissions.ForBuiltIn(UserRole.Admin));
        Assert.Equal(Permission.None, Permissions.ForBuiltIn(UserRole.None));
    }

    [Fact]
    public void AreaScopedGrantsRespectResourceScopeDependencyAreasAndFailClosed()
    {
        var model = AccessModel.Build(
            devices: [(1, 10), (2, 20)],
            tags:
            [
                (1, TagKind.Physical, (int?)1, (int?)null),
                (2, TagKind.Physical, (int?)2, (int?)null),
                (3, TagKind.Calculated, (int?)null, (int?)null)
            ],
            dependencies: [(3, 1), (3, 2)],
            users: [(10, UserRole.None, true), (11, UserRole.Admin, false), (12, UserRole.None, true)],
            assignments:
            [
                (10, Permission.View | Permission.Control | Permission.AckAlarm, (int?)10),
                (10, Permission.Configure | Permission.System, (int?)20),
                (12, Permission.View | Permission.System, (int?)null)
            ],
            builtAt: 1);

        var access = model.For(10);
        Assert.True(access.Has(Permission.View, 10));
        Assert.False(access.Has(Permission.View, 20));
        Assert.False(access.HasGlobal(Permission.View));
        Assert.True(access.Allows(AccessResource.Tag, AccessAction.Read, 10));
        Assert.False(access.Allows(AccessResource.Tag, AccessAction.Read, 20));
        Assert.True(access.Allows(AccessResource.Tag, AccessAction.Write, 10));
        Assert.False(access.Allows(AccessResource.Tag, AccessAction.Write, 20));
        Assert.True(access.Allows(AccessResource.Device, AccessAction.Control, 10));
        Assert.False(access.Allows(AccessResource.Device, AccessAction.Control, 20));
        Assert.True(access.Allows(AccessResource.Configuration, AccessAction.Configure, 20));
        Assert.False(access.Allows(AccessResource.Configuration, AccessAction.Configure, 10));

        // 全局作用域资源只有区域授权时不放行，哪怕在某个区域拥有 System 权限。
        Assert.False(access.Allows(AccessResource.Audit, AccessAction.List, 20));
        Assert.False(access.Allows(AccessResource.Audit, AccessAction.List));
        var tagWriteAreas = access.AreasWith(AccessResource.Tag, AccessAction.Write);
        Assert.NotNull(tagWriteAreas);
        Assert.Equal(new[] { 10 }, tagWriteAreas!.Order().ToArray());
        var configurationAreas = access.AreasWith(AccessResource.Configuration, AccessAction.Configure);
        Assert.NotNull(configurationAreas);
        Assert.Equal(new[] { 20 }, configurationAreas!.Order().ToArray());

        // 依赖两个区域的计算测点必须对全部依赖区域有权限；未知对象无全局授权时 fail-closed。
        Assert.True(access.AllowsTag(AccessResource.Tag, AccessAction.Read, 1));
        Assert.False(access.AllowsTag(AccessResource.Tag, AccessAction.Read, 3));
        Assert.False(access.AllowsTag(AccessResource.Tag, AccessAction.Read, 999));
        Assert.True(access.AllowsDevice(AccessResource.Device, AccessAction.Control, 1));
        Assert.False(access.AllowsDevice(AccessResource.Device, AccessAction.Control, 2));
        Assert.False(access.AllowsDevice(AccessResource.Device, AccessAction.Control, 999));

        // 显式全局授权才覆盖未知对象和全局资源。
        var global = model.For(12);
        Assert.Null(global.AreasWith(Permission.View));
        Assert.True(global.AllowsTag(AccessResource.Tag, AccessAction.Read, 999));
        Assert.True(global.Allows(AccessResource.Audit, AccessAction.List, 999));
        Assert.False(global.Allows(AccessResource.Tag, AccessAction.Write, 10));

        // 禁用用户没有授权，匿名调用同样没有授权。
        Assert.Empty(model.For(11).Grants);
        Assert.Empty(model.For(null).Grants);
        Assert.False(model.For(11).Allows(AccessResource.Tag, AccessAction.Read));
        Assert.False(model.For(null).Allows(AccessResource.Tag, AccessAction.Read, 10));
    }
}
