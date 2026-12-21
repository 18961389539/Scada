using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Scada.Server.Tests;

/// <summary>
/// 审计隔离区只对具备全局系统管理权限的账号开放：普通区域账号连列表与重放都不能访问，
/// 避免损坏审计的原始载荷通过普通操作日志或低权限接口暴露。
/// </summary>
public sealed class AuditDeadLetterApiTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    [Fact]
    public async Task OnlySystemAdministratorsCanListOrReplayQuarantinedAudits()
    {
        using var admin = await site.ClientAsync("admin");
        using var list = await admin.GetAsync("/api/audit-dead-letters");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, listBody.RootElement.ValueKind);

        using var missing = await admin.PostAsJsonAsync("/api/audit-dead-letters/999999/replay", new { payload = "{}" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
        Assert.Equal("audit_dead_letter_not_found", problem.RootElement.GetProperty("code").GetString());

        using var operatorClient = await site.ClientAsync("opA");
        using var deniedList = await operatorClient.GetAsync("/api/audit-dead-letters");
        Assert.Equal(HttpStatusCode.Forbidden, deniedList.StatusCode);
        using var deniedReplay = await operatorClient.PostAsJsonAsync("/api/audit-dead-letters/999999/replay", new { payload = "{}" });
        Assert.Equal(HttpStatusCode.Forbidden, deniedReplay.StatusCode);

        using var anonymous = site.CreateClient();
        using var anonymousList = await anonymous.GetAsync("/api/audit-dead-letters");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousList.StatusCode);
    }
}