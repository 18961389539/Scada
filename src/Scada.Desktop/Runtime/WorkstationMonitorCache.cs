using System.Text.Json;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

internal sealed class WorkstationMonitorCacheFile
{
    public int WorkstationId { get; set; }
    public int? LayoutId { get; set; }
    public int Count { get; set; }
    public string[]? DeviceNames { get; set; }
}

/// <summary>
/// 工作站显示器映射的本机缓存。守护进程启动时读取，不写入用户的 settings.json。
/// </summary>
internal static class WorkstationMonitorCache
{
    public const string FileName = "workstation-monitor-map.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string PathFor(DesktopPaths paths) => Path.Combine(paths.Root, FileName);

    public static void Save(DesktopPaths paths, int workstationId, int? layoutId, int count, string[]? deviceNames)
    {
        if (workstationId <= 0 || count < 1) return;
        var file = new WorkstationMonitorCacheFile
        {
            WorkstationId = workstationId,
            LayoutId = layoutId,
            Count = count,
            DeviceNames = deviceNames
        };
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(PathFor(paths), JsonSerializer.Serialize(file, Json));
    }

    public static DesktopSettings ApplyForLaunch(DesktopSettings settings, DesktopPaths paths)
    {
        if (!string.Equals(settings.Target.Kind, "workstation", StringComparison.OrdinalIgnoreCase)
            || settings.Target.WorkstationId is not int id || id <= 0)
            return settings;
        try
        {
            var path = PathFor(paths);
            if (!File.Exists(path)) return settings;
            var file = JsonSerializer.Deserialize<WorkstationMonitorCacheFile>(File.ReadAllText(path), Json);
            if (file is null || file.WorkstationId != id || file.Count < 1) return settings;
            return new DesktopSettings
            {
                Version = settings.Version,
                ServerUrl = settings.ServerUrl,
                UserName = settings.UserName,
                ClientId = settings.ClientId,
                PasswordCipher = settings.PasswordCipher,
                SavePassword = settings.SavePassword,
                Display = settings.Display,
                KeepAwake = settings.KeepAwake,
                AutoStart = settings.AutoStart,
                AllowDownloads = settings.AllowDownloads,
                DownloadDirectory = settings.DownloadDirectory,
                LockedFields = settings.LockedFields,
                ManagedAutostart = settings.ManagedAutostart,
                ConfigScope = settings.ConfigScope,
                Target = new DesktopTarget
                {
                    Kind = settings.Target.Kind,
                    ScreenId = settings.Target.ScreenId,
                    LayoutId = file.LayoutId ?? settings.Target.LayoutId,
                    PlaylistId = settings.Target.PlaylistId,
                    LayoutMonitorCount = file.Count,
                    LayoutMonitorDeviceNames = file.DeviceNames,
                    LayoutMonitorIndex = settings.Target.LayoutMonitorIndex,
                    WorkstationId = settings.Target.WorkstationId,
                    WorkstationName = settings.Target.WorkstationName,
                    TargetName = settings.Target.TargetName,
                    MonitorOnly = settings.Target.MonitorOnly
                }
            };
        }
        catch (Exception exception)
        {
            DesktopLogger.Warn("读取工作站显示器映射缓存失败：" + exception.Message);
            return settings;
        }
    }
}
