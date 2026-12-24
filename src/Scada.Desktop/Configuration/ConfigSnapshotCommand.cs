using Scada.Desktop.Runtime;

namespace Scada.Desktop.Configuration;

/// <summary>命令行查看/恢复配置版本备份，便于现场在设置窗口无法打开时先恢复到已知可用版本。</summary>
internal static class ConfigSnapshotCommand
{
    public static bool IsRequested(string[] args) => args.Any(arg =>
        string.Equals(arg, "--list-config-backups", StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, "--restore-config-snapshot", StringComparison.OrdinalIgnoreCase)
        || arg.StartsWith("--restore-config-snapshot=", StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, "--restore-latest-config", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args, DesktopPaths paths)
    {
        try
        {
            var store = new ConfigSnapshotStore(paths.SettingsFile);
            if (args.Any(arg => string.Equals(arg, "--list-config-backups", StringComparison.OrdinalIgnoreCase)))
            {
                var snapshots = store.List();
                if (snapshots.Count == 0) Console.WriteLine("尚无配置版本备份");
                foreach (var item in snapshots) Console.WriteLine(item);
                return 0;
            }
            string? snapshot;
            if (args.Any(arg => string.Equals(arg, "--restore-latest-config", StringComparison.OrdinalIgnoreCase)))
                snapshot = store.Latest() ?? throw new FileNotFoundException("尚无配置版本备份");
            else snapshot = ValueOf(args, "--restore-config-snapshot") ?? throw new ArgumentException("缺少 --restore-config-snapshot <文件>");
            var restored = store.Restore(snapshot);
            Console.WriteLine("已恢复配置：" + restored);
            Console.WriteLine("如恢复的是其他用户/机器的备份，请打开设置重新输入保存的密码（DPAPI 密文不可跨用户解密）。");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("恢复配置失败：" + exception.Message);
            return 2;
        }
    }

    private static string? ValueOf(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length ? args[i + 1] : null;
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..];
        }
        return null;
    }
}
