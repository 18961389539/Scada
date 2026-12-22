using System.Globalization;
using System.Text;
using System.Text.Json;
using Scada.Desktop.Api;
using Scada.Desktop.Configuration;

namespace Scada.Desktop.Runtime;

/// <summary>
/// 在页面脚本执行前把会话写入 localStorage，使前端路由守卫直接进入目标画面。
/// 同一进程用 sessionStorage 标记只注入一次，避免覆盖前端续期后的新 token。
/// </summary>
internal static class InjectionScript
{
    public static string Build(DesktopSettings settings, SessionData? session, string bootId, bool force = false, string? serverUrl = null, string? failoverFrom = null, RecoveryMarker? recovery = null)
    {
        var origin = new Uri(serverUrl ?? settings.ServerUrl).GetLeftPart(UriPartial.Authority);
        var builder = new StringBuilder("(function(){try{if(window.top!==window.self)return;");
        builder.Append("if(location.origin!==").Append(Js(origin)).Append(")return;");
        if (recovery is not null)
        {
            // 页面自动恢复标记必须先于“本进程已注入过”的提前返回写入，否则重载后前端看不到恢复提示；
            // 后面的守卫脚本据此短时禁止无用户手势的控制写请求，确保恢复过程不会自动提交未完成的设备操作。
            builder.Append("sessionStorage.setItem(").Append(Js(RecoveryGuard.MarkerKey)).Append(',').Append(Js(recovery.ToSessionJson())).Append(");");
            builder.Append(RecoveryGuard.BuildInlineScript());
        }
        if (!force)
        {
            builder.Append("if(sessionStorage.getItem(").Append(Js(FrontendContract.DesktopBootKey)).Append(")===")
                .Append(Js(bootId)).Append(")return;");
        }

        if (!string.IsNullOrWhiteSpace(failoverFrom))
        {
            // 主备切换后前端只从服务器重新查询待处理控制（只读），不重放任何控制提交。
            builder.Append("sessionStorage.setItem(").Append(Js(FrontendContract.FailoverKey))
                .Append(",JSON.stringify({from:").Append(Js(failoverFrom!)).Append(",at:Date.now()}));");
        }

        if (session is not null)
        {
            builder.Append("localStorage.setItem(").Append(Js(FrontendContract.TokenKey)).Append(',').Append(Js(session.Token)).Append(");");
            builder.Append("localStorage.setItem(").Append(Js(FrontendContract.UserKey)).Append(',').Append(Js(session.UserJson)).Append(");");
            builder.Append("localStorage.setItem(").Append(Js(FrontendContract.ExpiresKey)).Append(',').Append(Js(session.ExpiresAt)).Append(");");
            if (!string.IsNullOrWhiteSpace(session.Locale))
            {
                builder.Append("localStorage.setItem(").Append(Js(FrontendContract.LocaleKey)).Append(',')
                    .Append(Js(session.Locale!)).Append(");");
            }
        }

        if (settings.Target.WorkstationId is int workstationId
            && (settings.Target.Kind == "workstation" || settings.Target.MonitorOnly))
        {
            builder.Append("localStorage.setItem(").Append(Js(FrontendContract.WorkstationIdKey)).Append(',')
                .Append(Js(workstationId.ToString(CultureInfo.InvariantCulture))).Append(");");
            if (!string.IsNullOrWhiteSpace(settings.Target.WorkstationName))
            {
                builder.Append("localStorage.setItem(").Append(Js(FrontendContract.WorkstationKey)).Append(',')
                    .Append(Js(settings.Target.WorkstationName!)).Append(");");
            }
            else
            {
                builder.Append("localStorage.removeItem(").Append(Js(FrontendContract.WorkstationKey)).Append(");");
            }
        }
        else
        {
            builder.Append("localStorage.removeItem(").Append(Js(FrontendContract.WorkstationIdKey)).Append(");");
            builder.Append("localStorage.removeItem(").Append(Js(FrontendContract.WorkstationKey)).Append(");");
        }

        if (settings.Target.MonitorOnly)
        {
            builder.Append("localStorage.setItem(").Append(Js(FrontendContract.MonitorOnlyKey)).Append(',').Append(Js("1")).Append(");");
        }
        else
        {
            builder.Append("localStorage.removeItem(").Append(Js(FrontendContract.MonitorOnlyKey)).Append(");");
        }

        builder.Append("sessionStorage.setItem(").Append(Js(FrontendContract.DesktopBootKey)).Append(',')
            .Append(Js(bootId)).Append(");");
        builder.Append("}catch(e){}})();");
        return builder.ToString();
    }

    private static string Js(string value) => JsonSerializer.Serialize(value);
}
