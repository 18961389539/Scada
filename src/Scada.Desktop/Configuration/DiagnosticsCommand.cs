using Scada.Desktop.Runtime;

namespace Scada.Desktop.Configuration;

/// <summary>
/// --export-diagnostics [--output 文件或目录]：不打开任何窗口，直接从本机配置、安装清单和
/// 运行状态快照生成诊断清单。Windows 标准用户可在故障现场或脚本里直接调用。
/// --export-fault-package [--output 文件或目录]：生成包含诊断清单、运行状态、稳定性/资源摘要与最近日志的 zip 故障诊断包。
/// </summary>
internal static class DiagnosticsCommand
{
    public static bool IsRequested(string[] args) =>
        args.Any(arg => string.Equals(arg, "--export-diagnostics", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arg, "--export-fault-package", StringComparison.OrdinalIgnoreCase));

    public static bool IsFaultPackageRequested(string[] args) =>
        args.Any(arg => string.Equals(arg, "--export-fault-package", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args, DesktopPaths paths)
    {
        try
        {
            var faultPackage = IsFaultPackageRequested(args);
            var output = ValueOf(args, "--output");
            var store = new SettingsStore(paths.SettingsFile);
            var user = store.Load(out var userError);
            var machine = new MachineSettingsStore(paths.MachineSettingsFile).Load(out var machineError);
            var managedAutostart = InstallManifestStore.IsManagedAutostart(paths);
            var resolved = DesktopConfigResolver.Resolve(user, machine, managedAutostart);
            var manifest = DesktopDiagnostics.Capture(paths, resolved?.Settings, resolved?.Error ?? userError ?? machineError);

            string path;
            var toDirectory = string.IsNullOrWhiteSpace(output)
                || (Directory.Exists(Path.GetFullPath(output))
                    || output.EndsWith(Path.DirectorySeparatorChar)
                    || output.EndsWith('/'));
            if (faultPackage)
            {
                if (toDirectory)
                {
                    path = DesktopFaultPackage.ExportToDirectory(
                        string.IsNullOrWhiteSpace(output) ? paths.DiagnosticsDirectory : Path.GetFullPath(output), paths, manifest);
                }
                else
                {
                    var full = Path.GetFullPath(output!);
                    DesktopFaultPackage.ExportToFile(full, paths, manifest);
                    path = full;
                }
            }
            else if (!toDirectory)
            {
                var full = Path.GetFullPath(output!);
                DesktopDiagnostics.ExportToFile(manifest, full);
                path = full;
            }
            else
            {
                path = DesktopDiagnostics.Export(manifest, string.IsNullOrWhiteSpace(output) ? paths.DiagnosticsDirectory : Path.GetFullPath(output));
            }
            Console.WriteLine(path);
            Console.WriteLine(DesktopDiagnostics.FormatSummary(manifest));
            return 0;
        }
        catch (Exception exception)
        {
            DesktopLogger.Error("导出诊断清单失败", exception);
            Console.Error.WriteLine("导出诊断清单失败：" + exception.Message);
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