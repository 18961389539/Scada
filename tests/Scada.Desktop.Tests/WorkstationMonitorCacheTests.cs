using Scada.Desktop.Configuration;
using Scada.Desktop.Runtime;

namespace Scada.Desktop.Tests;

public sealed class WorkstationMonitorCacheTests
{
    [Fact]
    public void ApplyForLaunchUsesCacheWithoutChangingOriginalSettings()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-ws-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var paths = new DesktopPaths(root);
            var settings = new DesktopSettings
            {
                Target = new DesktopTarget
                {
                    Kind = "workstation",
                    WorkstationId = 7,
                    LayoutMonitorCount = 1
                }
            };
            WorkstationMonitorCache.Save(paths, 7, 12, 2, ["\\\\.\\A", "\\\\.\\B"]);
            var launch = WorkstationMonitorCache.ApplyForLaunch(settings, paths);
            Assert.Equal(2, launch.Target.LayoutMonitorCount);
            Assert.NotNull(launch.Target.LayoutMonitorDeviceNames);
            Assert.Equal(["\\\\.\\A", "\\\\.\\B"], launch.Target.LayoutMonitorDeviceNames);
            Assert.Equal(1, settings.Target.LayoutMonitorCount);
            Assert.Null(settings.Target.LayoutMonitorDeviceNames);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 临时目录 */ }
        }
    }
}
