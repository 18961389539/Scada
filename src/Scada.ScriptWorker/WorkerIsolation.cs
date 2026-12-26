using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace Scada.ScriptWorker;

/// <summary>
/// Worker 启动自检：在生产强制模式下确认自己确实运行在低权限账户、Windows Job Object
/// 或 Linux systemd/cgroup 沙箱中，并且工作目录位于部署授权目录内；不满足就拒绝启动，
/// 避免配置疏漏时静默退化成与 Server 同权限的普通子进程。
/// </summary>
internal static class WorkerIsolation
{
    public static IReadOnlyList<string> ValidateStartup()
    {
        var errors = new List<string>();
        var requireRestricted = Flag("SCADA_SCRIPT_REQUIRE_RESTRICTED_IDENTITY");
        var expectedUser = Environment.GetEnvironmentVariable("SCADA_SCRIPT_EXPECT_USER")?.Trim();
        var allowed = ReadAllowedDirectories();

        if (allowed.Length > 0)
        {
            var current = Path.GetFullPath(Environment.CurrentDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var inside = allowed.Any(directory =>
            {
                var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(current, root, PathComparison)
                    || current.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
            });
            if (!inside) errors.Add($"脚本工作目录 {current} 不在部署授权的 AllowedDirectories 内。");
        }

        if (OperatingSystem.IsWindows())
        {
            if (!string.IsNullOrWhiteSpace(expectedUser))
            {
                var actual = WindowsIdentity.GetCurrent().Name;
                if (!string.Equals(actual, expectedUser, StringComparison.OrdinalIgnoreCase)
                    && !actual.EndsWith("\\" + expectedUser, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"脚本 Worker 运行身份为 {actual}，与受限账户 {expectedUser} 不一致。");
            }
            if (requireRestricted)
            {
                using var identity = WindowsIdentity.GetCurrent();
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    errors.Add("脚本 Worker 不得以管理员或内置 Administrators 组身份运行。");
                var joined = false;
                using var currentProcess = Process.GetCurrentProcess();
                // 宿主 Process.Start 后立即 AssignProcessToJobObject；Worker 启动自检与宿主存在毫秒级竞争，短暂等待赋值完成。
                for (var attempt = 0; attempt < 100; attempt++)
                {
                    if (IsProcessInJob(currentProcess.Handle, IntPtr.Zero, out var inJob) && inJob) { joined = true; break; }
                    Thread.Sleep(20);
                }
                if (!joined)
                    errors.Add("脚本 Worker 未加入 Windows Job Object，拒绝以无资源上限的方式运行。");
            }
            return errors;
        }

        if (requireRestricted || Flag("SCADA_SCRIPT_SYSTEMD_SANDBOX"))
        {
            if (!OperatingSystem.IsLinux())
            {
                errors.Add("当前操作系统不支持已配置的 Linux systemd 沙箱自检。");
                return errors;
            }
            if (!string.IsNullOrWhiteSpace(expectedUser))
            {
                var user = Environment.UserName;
                if (!string.Equals(user, expectedUser, StringComparison.Ordinal))
                    errors.Add($"脚本 Worker 运行身份为 {user}，与独立沙箱账户 {expectedUser} 不一致。");
            }
            try
            {
                var cgroup = File.ReadAllText("/proc/self/cgroup");
                if (!cgroup.Contains("scada-script", StringComparison.Ordinal))
                    errors.Add("脚本 Worker 未运行在独立的 scada-script systemd cgroup 中。");
                var status = File.ReadAllText("/proc/self/status");
                if (!status.Contains("NoNewPrivs:\t1", StringComparison.Ordinal))
                    errors.Add("脚本 Worker 未启用 NoNewPrivileges。");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add("无法读取 /proc 自检 systemd 沙箱状态：" + exception.Message);
            }
        }
        return errors;
    }

    public static string[] ReadAllowedDirectories()
    {
        var json = Environment.GetEnvironmentVariable("SCADA_SCRIPT_ALLOWED_DIRECTORIES_JSON");
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string[] ReadTrustedSigningKeys()
    {
        var encoded = Environment.GetEnvironmentVariable("SCADA_SCRIPT_TRUSTED_SIGNING_KEYS");
        if (string.IsNullOrWhiteSpace(encoded)) return [];
        var keys = new List<string>();
        foreach (var part in encoded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try { keys.Add(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(part))); }
            catch (FormatException) { }
        }
        return keys.ToArray();
    }

    private static bool Flag(string name) =>
        string.Equals(Environment.GetEnvironmentVariable(name), "1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Environment.GetEnvironmentVariable(name), "true", StringComparison.OrdinalIgnoreCase);

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr processHandle, IntPtr jobHandle, [MarshalAs(UnmanagedType.Bool)] out bool result);
}
