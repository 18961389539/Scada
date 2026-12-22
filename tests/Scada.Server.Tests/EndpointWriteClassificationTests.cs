using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Scada.Server.Auth;

namespace Scada.Server.Tests;

public sealed class EndpointWriteClassificationTests(AuthorizationTests.Site site) : IClassFixture<AuthorizationTests.Site>
{
    // 原先写在 ClientControlPolicy 里的路径清单。留在测试里，用来保证现有现场写没有在换成元数据时被降级。
    private const string LegacyFieldPaths = @"^/api/(commands|project-acceptance/(write-tests|device-action-authorizations)|screens/\d+/actions/[^/]+|control/requests/[^/]+/(approve|reject)|control/sequences/\d+/start|control/runs/\d+/(abort|field-check)|control/lockouts|control/lockouts/\d+/remove|control/modes/\d+|recipes/\d+/download|recipes/downloads/\d+/abort|annunciators/\d+/(silence|clear-silence|test)|annunciators/(silence-visible|ack-visible)|alarm-rules/\d+/(shelve|unshelve|out-of-service)|traceability/jobs/\d+/scan|devices/\d+/diagnostics/reconnect|devices/\d+/acquisition-path(/auto)?|devices/\d+/test|devices/test-draft|simulation/\d+/(force|release|fault|reset)|calc-jobs/\d+/(invoke|reset|maintenance-done|acknowledge-writes)|alarms/\d+/(ack|notes)|oee/downtimes|oee/downtimes/\d+|oee/downtimes/\d+/confirm|oee/corrections|quality/inspections|quality/inspections/\d+|quality/inspections/\d+/delete|work-orders|work-orders/\d+|work-orders/\d+/status|work-orders/\d+/parts|work-orders/candidates|work-orders/candidates/from-alarms|work-orders/candidates/\d+/(convert|dismiss)|spc/charts/\d+/sample|oee/counters/reset|maintenance-plans/\d+/order|recipes/upload|production-batches|production-batches/\d+/abort)$";

    [Fact]
    public void EveryNonGetEndpointDeclaresWhetherItChangesTheField()
    {
        var legacy = new Regex(LegacyFieldPaths, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var missing = new List<string>();
        var demoted = new List<string>();
        var unexpected = new List<string>();
        foreach (var endpoint in site.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods is not null && methods.Count > 0 && methods.All(method => method is "GET" or "HEAD" or "OPTIONS" or "TRACE"))
                continue;
            var pattern = endpoint.RoutePattern.RawText ?? "";
            var label = $"{(methods is null || methods.Count == 0 ? "*" : string.Join(",", methods))} {pattern}";
            var kind = endpoint.Metadata.GetMetadata<EndpointWriteClassification>()?.Kind;
            if (kind is null)
            {
                missing.Add(label);
                continue;
            }
            var sample = Sample(pattern);
            var field = sample == "/api/v1/commands" || legacy.IsMatch(sample);
            if (field && kind != EndpointWriteKind.FieldControl) demoted.Add(label);
            if (kind == EndpointWriteKind.FieldControl && !field) unexpected.Add(label);
        }

        Assert.True(missing.Count == 0,
            "以下非 GET 端点没有声明写入类别。现场写用 RequireControlSession，组态写用 MarkConfigurationWrite，只读计算用 MarkReadOnlyQuery：\n" + string.Join("\n", missing));
        Assert.True(demoted.Count == 0,
            "以下现场写没有标成 RequireControlSession，监视工位和移动端禁写会被绕过：\n" + string.Join("\n", demoted));
        Assert.True(unexpected.Count == 0,
            "以下端点被标成现场写，但不在现场写清单里。组态接口标错会让只监视工位无法保存：\n" + string.Join("\n", unexpected));
    }

    private static string Sample(string pattern)
    {
        var path = Regex.Replace(pattern, @"\{[A-Za-z_][A-Za-z0-9_]*(?::([A-Za-z0-9]+))?\}", match =>
        {
            var kind = match.Groups[1].Value;
            if (kind is "int" or "long" or "double" or "float" or "decimal") return "1";
            if (kind == "guid") return "11111111-1111-1111-1111-111111111111";
            return "x";
        });
        if (!path.StartsWith('/')) path = "/" + path;
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }
}
