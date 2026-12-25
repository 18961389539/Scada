using Scada.Core.Interfaces;
using Scada.Core.Options;
using Microsoft.Extensions.Options;

namespace Scada.Server.Devices;

public static class DeviceHttp
{
    // 出站目标白名单属于部署策略，只在保存时读取一次；运行时采集器还会再校验一次。
    public static ScadaSettings? Settings(HttpContext http) =>
        http.RequestServices.GetService<IOptions<ScadaSettings>>()?.Value;

    public static IProtocolDriverAvailability? Drivers(HttpContext http) =>
        http.RequestServices.GetService<IProtocolDriverAvailability>();
}
