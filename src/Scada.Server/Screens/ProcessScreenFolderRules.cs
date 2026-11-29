using Microsoft.EntityFrameworkCore;
using Scada.Data;

namespace Scada.Server.Screens;

public static class ProcessScreenFolderRules
{
    public const int MaxNameLength = 80;
    public const int MaxDepth = 8;

    public static string? ValidateName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length is < 1 or > MaxNameLength) return "文件夹名称须为 1～80 个字符";
        return null;
    }

    public static async Task<string?> EnsureAssignableAsync(
        ConfigDbContext db, int? folderId, int? screenAreaId, CancellationToken ct)
    {
        if (folderId is null) return null;
        var folder = await db.ProcessScreenFolders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == folderId, ct);
        if (folder is null) return "文件夹不存在";
        if (folder.AreaId != screenAreaId) return "文件夹必须与画面属于同一区域";
        return null;
    }

    public static async Task<string?> EnsureParentAsync(
        ConfigDbContext db, int? areaId, int? parentId, int? selfId, CancellationToken ct)
    {
        if (parentId is null) return null;
        var parent = await db.ProcessScreenFolders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == parentId, ct);
        if (parent is null) return "上级文件夹不存在";
        if (parent.AreaId != areaId) return "上级文件夹必须属于同一区域";
        if (selfId is int id && (parent.Id == id || await IsAncestorAsync(db, parent.ParentId, id, ct)))
            return "不能把文件夹放到自己的下级";
        var depth = 1;
        var cursor = parent.ParentId;
        while (cursor is int pid)
        {
            depth++;
            if (depth >= MaxDepth) return "文件夹最多嵌套 8 层";
            cursor = await db.ProcessScreenFolders.AsNoTracking()
                .Where(x => x.Id == pid).Select(x => x.ParentId).SingleOrDefaultAsync(ct);
        }
        return null;
    }

    public static async Task<string?> EnsureUniqueNameAsync(
        ConfigDbContext db, int? areaId, int? parentId, string name, int? selfId, CancellationToken ct)
    {
        var clash = await db.ProcessScreenFolders.AsNoTracking().AnyAsync(
            x => x.AreaId == areaId && x.ParentId == parentId && x.Name == name && x.Id != (selfId ?? 0), ct);
        return clash ? "同一位置已有同名文件夹" : null;
    }

    private static async Task<bool> IsAncestorAsync(ConfigDbContext db, int? start, int targetId, CancellationToken ct)
    {
        var cursor = start;
        var guard = 0;
        while (cursor is int id && guard++ < MaxDepth + 1)
        {
            if (id == targetId) return true;
            cursor = await db.ProcessScreenFolders.AsNoTracking()
                .Where(x => x.Id == id).Select(x => x.ParentId).SingleOrDefaultAsync(ct);
        }
        return false;
    }
}
