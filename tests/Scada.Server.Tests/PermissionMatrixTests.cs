using Scada.Core.Security;
using Scada.Server.Auth;

namespace Scada.Server.Tests;

public sealed class PermissionMatrixTests
{
    [Fact]
    public void PermissionMatrixCoversEveryResourceActionCombination()
    {
        var resources = Enum.GetValues<AccessResource>();
        var actions = Enum.GetValues<AccessAction>();

        Assert.Equal(resources.Length * actions.Length, PermissionMatrix.Cells.Length);
        Assert.Equal(PermissionMatrix.Cells.Length, PermissionMatrix.Cells.Select(x => (x.Resource, x.Action)).Distinct().Count());

        foreach (var resource in resources)
        foreach (var action in actions)
        {
            var cell = PermissionMatrix.Require(resource, action);
            Assert.Equal(resource, cell.Resource);
            Assert.Equal(action, cell.Action);
            Assert.NotEqual(Permission.None, cell.Permission);
            Assert.True(cell.Scope is AccessScope.Area or AccessScope.Global);
            var policy = AccessPolicies.For(resource, action);
            Assert.Equal(cell.Scope == AccessScope.Global ? "Global:" : "Perm:", policy[..(policy.IndexOf(':') + 1)]);
            Assert.EndsWith(cell.Permission.ToString(), policy);
        }

        // 关键动作映射：导出、实时订阅、历史回放、写入、确认、全局管理。
        Assert.Equal(new PermissionCell(AccessResource.Tag, AccessAction.Export, Permission.Configure, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Tag, AccessAction.Export));
        Assert.Equal(new PermissionCell(AccessResource.Tag, AccessAction.Write, Permission.Control, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Tag, AccessAction.Write));
        Assert.Equal(new PermissionCell(AccessResource.Alarm, AccessAction.Ack, Permission.AckAlarm, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Alarm, AccessAction.Ack));
        Assert.Equal(new PermissionCell(AccessResource.Device, AccessAction.Control, Permission.Control, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Device, AccessAction.Control));
        Assert.Equal(new PermissionCell(AccessResource.Realtime, AccessAction.Subscribe, Permission.View, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Realtime, AccessAction.Subscribe));
        Assert.Equal(new PermissionCell(AccessResource.History, AccessAction.Playback, Permission.View, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.History, AccessAction.Playback));
        Assert.Equal(new PermissionCell(AccessResource.Report, AccessAction.Export, Permission.View, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Report, AccessAction.Export));
        Assert.Equal(new PermissionCell(AccessResource.Control, AccessAction.Control, Permission.Control, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Control, AccessAction.Control));
        Assert.Equal(new PermissionCell(AccessResource.Recipe, AccessAction.Write, Permission.Control, AccessScope.Area),
            PermissionMatrix.Require(AccessResource.Recipe, AccessAction.Write));
        Assert.Equal(new PermissionCell(AccessResource.User, AccessAction.Manage, Permission.ManageUsers, AccessScope.Global),
            PermissionMatrix.Require(AccessResource.User, AccessAction.Manage));
        Assert.Equal(new PermissionCell(AccessResource.Audit, AccessAction.List, Permission.System, AccessScope.Global),
            PermissionMatrix.Require(AccessResource.Audit, AccessAction.List));
    }
}