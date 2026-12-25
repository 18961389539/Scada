using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;
using Scada.Server.Assets.Dtos;
using Scada.Server.Assets.Validators;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Services;

namespace Scada.Server.Assets.Commands;

public static class AssetCommands
{
    public static Task<IResult> CreateAsync(AssetRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "asset-create", async (db, token) =>
        {
            var areaId = request.AreaId ?? Area.DefaultId;
            if (request.DeviceId is int deviceId)
            {
                var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId, token);
                if (device is null) return EndpointHelpers.BadRequest("关联采集设备不存在");
                if (request.AreaId is null) areaId = device.AreaId;
            }
            if (await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Configure, $"创建设备资产：{request.Name}") is { } denied) return denied;
            var retiring = request.Status == AssetStatus.Retired;
            var retireReason = request.StatusReason?.Trim();
            if (AssetRules.RequireRetirementReason(retiring, retireReason) is { } reasonError) return EndpointHelpers.BadRequest(reasonError);
            var asset = new Asset
            {
                Code = request.Code?.Trim() ?? "", Name = request.Name?.Trim() ?? "", Category = request.Category?.Trim() ?? "",
                Model = request.Model?.Trim() ?? "", Manufacturer = request.Manufacturer?.Trim() ?? "", SerialNumber = request.SerialNumber?.Trim() ?? "",
                Location = request.Location?.Trim() ?? "", AreaId = areaId, DeviceId = request.DeviceId, Status = request.Status,
                CommissionedTs = request.CommissionedTs, WarrantyUntilTs = request.WarrantyUntilTs,
                Description = request.Description?.Trim() ?? "", Enabled = request.Enabled,
                CreatedTs = ScadaTime.NowMs(), UpdatedTs = ScadaTime.NowMs(), UpdatedBy = http.User.GetUserName()
            };
            var error = AssetValidation.Asset(asset);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.Assets.AnyAsync(x => x.Code == asset.Code, token)) return EndpointHelpers.BadRequest("资产编号已存在");
            db.Assets.Add(asset);
            if (retiring)
                Audit.Enqueue(db, http, $"资产报废：{asset.Code}（{retireReason}）", "Asset", null, null, asset, lateTargetId: () => asset.Id);
            // 报废已有专门文案：抑制自动那条，否则一次创建会落「创建资产」+「资产报废」两行。
            try { using (retiring ? AuditContext.Suppress() : null) await db.SaveChangesAsync(token); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("资产编号已存在"); }
            return Results.Created($"/api/assets/{asset.Id}", asset);
        }, ct);

    public static Task<IResult> UpdateAsync(int id, AssetRequest request, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "asset-update", async (db, token) =>
        {
            var asset = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, token);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"修改设备资产 #{id}") is { } denied) return denied;
            if (AssetWriteGuards.IsStale(asset.Revision, asset.UpdatedTs,
                    request.Revision, request.ExpectedRevision, request.Version, request.ExpectedVersion, request.ExpectedUpdatedTs))
                return AssetWriteGuards.Conflict();
            var retiring = request.Status == AssetStatus.Retired && asset.Status != AssetStatus.Retired;
            var retireReason = request.StatusReason?.Trim();
            if (AssetRules.RequireRetirementReason(retiring, retireReason) is { } reasonError) return EndpointHelpers.BadRequest(reasonError);
            var before = EndpointHelpers.JsonCopy(asset);
            var areaId = request.AreaId ?? asset.AreaId;
            if (areaId != asset.AreaId && await EndpointHelpers.RequireAreaAsync(http, areaId, Permission.Configure, $"移动设备资产 #{id}") is { } deniedArea) return deniedArea;
            if (request.DeviceId is int deviceId)
            {
                var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId, token);
                if (device is null) return EndpointHelpers.BadRequest("关联采集设备不存在");
                if (request.AreaId is null) areaId = device.AreaId;
            }
            asset.Code = request.Code?.Trim() ?? ""; asset.Name = request.Name?.Trim() ?? ""; asset.Category = request.Category?.Trim() ?? "";
            asset.Model = request.Model?.Trim() ?? ""; asset.Manufacturer = request.Manufacturer?.Trim() ?? ""; asset.SerialNumber = request.SerialNumber?.Trim() ?? "";
            asset.Location = request.Location?.Trim() ?? ""; asset.AreaId = areaId; asset.DeviceId = request.DeviceId; asset.Status = request.Status;
            asset.CommissionedTs = request.CommissionedTs; asset.WarrantyUntilTs = request.WarrantyUntilTs;
            asset.Description = request.Description?.Trim() ?? ""; asset.Enabled = request.Enabled;
            asset.UpdatedTs = ScadaTime.NowMs(); asset.UpdatedBy = http.User.GetUserName();
            var error = AssetValidation.Asset(asset);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            if (await db.Assets.AnyAsync(x => x.Id != id && x.Code == asset.Code, token)) return EndpointHelpers.BadRequest("资产编号已存在");
            if (retiring)
                Audit.Enqueue(db, http, $"资产报废：{asset.Code}（{retireReason}）", "Asset", asset.Id, before, asset);
            try
            {
                // 同创建：报废时用专门文案，抑制泛化的「修改资产」。
                using (retiring ? AuditContext.Suppress() : null) await db.SaveChangesAsync(token);
            }
            catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("资产编号已存在"); }
            return Results.Ok(asset);
        }, ct);

    public static Task<IResult> DeleteAsync(int id, HttpContext http,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        IdempotentWrite.ExecuteAsync(http, factory, "asset-delete", async (db, token) =>
        {
            var asset = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, token);
            if (asset is null) return Results.NotFound();
            if (await EndpointHelpers.RequireAreaAsync(http, asset.AreaId, Permission.Configure, $"删除设备资产 #{id}") is { } denied) return denied;
            if (await db.MaintenanceWorkOrders.AnyAsync(x => x.AssetId == id &&
                    (x.Status == WorkOrderStatus.Open || x.Status == WorkOrderStatus.InProgress || x.Status == WorkOrderStatus.OnHold), token))
                return EndpointHelpers.BadRequest("该资产仍有未关闭的维护工单，请先完成或取消工单");
            db.Assets.Remove(asset);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return AssetWriteGuards.Conflict(); }
            return Results.NoContent();
        }, ct);
}
