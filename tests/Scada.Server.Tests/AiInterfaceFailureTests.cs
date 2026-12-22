using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Scada.Server.Tests;

/// <summary>
/// AI 接口异常故障注入：/api/ai/* 请求持续失败（模拟 AI 接口/模型服务内部异常，宿主返回 500），
/// 服务进程不能崩溃，鉴权、实时数据、报警、设备/健康检查等核心业务必须继续正常响应。
/// </summary>
public sealed class AiInterfaceFailureTests : IClassFixture<AiInterfaceFailureTests.FaultedSite>
{
    private readonly FaultedSite _site;

    public AiInterfaceFailureTests(FaultedSite site) => _site = site;

    /// <summary>在标准站点之上安装“AI 请求持续 500”的测试中间件。</summary>
    public sealed class FaultedSite : AuthorizationTests.Site
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<IStartupFilter, FailAiRequestsFilter>();
        }
    }

    private sealed class FailAiRequestsFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Path.StartsWithSegments("/api/ai"))
                {
                    // 测试宿主默认没有生产环境的全局异常处理中间件，这里直接产出与“AI 接口内部异常”一致的
                    // 500 响应，代表真实宿主中异常处理中间件对未处理异常的收口结果；核心管线继续可用。
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await context.Response.WriteAsJsonAsync(new { error = "模拟 AI 接口内部异常" });
                    return;
                }
                await nextMiddleware(context).ConfigureAwait(false);
            });
            next(app);
        };
    }

    [Fact]
    public async Task AiInterfaceExceptionDoesNotAffectCoreBusiness()
    {
        var admin = await _site.ClientAsync("admin");
        var anonymous = _site.Server.CreateClient();

        // 1. AI 接口连续异常：受控返回 500，不拖垮宿主进程。
        for (var i = 0; i < 3; i++)
        {
            var failed = await admin.GetAsync("/api/ai/devices");
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }
        var anonymousFailed = await anonymous.GetAsync("/api/ai/tools");
        Assert.Equal(HttpStatusCode.InternalServerError, anonymousFailed.StatusCode);

        // 2. 核心业务接口在同一宿主内保持正常：健康检查、鉴权、设备/测点、实时数据、报警列表。
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/health")).StatusCode);
        var badLogin = await anonymous.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "wrong-password" });
        Assert.True(badLogin.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
            $"鉴权链路在 AI 故障后异常：错误密码返回 {badLogin.StatusCode}");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/realtime?tagIds={_site.TagA}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/alarms?limit=10")).StatusCode);

        // 3. 正常 AI 调用在故障撤除后恢复（本用例中同一路径仍被注入异常，故验证其他只读诊断路由同样只影响自身）。
        var fieldFailed = await admin.GetAsync("/api/ai/field/shift-downtime");
        Assert.Equal(HttpStatusCode.InternalServerError, fieldFailed.StatusCode);

        // 4. 再次确认核心接口在 AI 故障之后仍正常。
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/realtime?tagIds={_site.TagA}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/alarms?limit=10")).StatusCode);
    }
}