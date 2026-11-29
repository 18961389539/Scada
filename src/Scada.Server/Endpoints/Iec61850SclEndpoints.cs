using System.Text;
using Scada.Core.Protocols;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record Iec61850SclParseResult(
    IReadOnlyList<string> IedNames,
    IReadOnlyList<Iec61850SclAttribute> Attributes,
    int Truncated);

public static class Iec61850SclEndpoints
{
    public static void MapIec61850SclEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/protocols/iec61850/scl/parse", ParseAsync)
            .DisableAntiforgery()
            .RequireAuthorization(AccessPolicies.Configure)
            .WithSummary("Parse an SCD/ICD/CID file offline and list data attributes");
    }

    private static async Task<IResult> ParseAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        string xml;
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
                return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.file.missing", "file", "请上传 SCD、ICD 或 CID 文件")]);
            if (file.Length > Iec61850Scl.MaxXmlBytes)
                return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.file.tooLarge", "file", "SCL 文件过大（最多 8 MB）")]);
            using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            xml = await reader.ReadToEndAsync(cancellationToken);
        }
        else
        {
            if (request.ContentLength is > Iec61850Scl.MaxXmlBytes)
                return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.file.tooLarge", "file", "SCL 文件过大（最多 8 MB）")]);
            using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            xml = await reader.ReadToEndAsync(cancellationToken);
        }

        if (!Iec61850Scl.TryParse(xml, out var document, out var error))
            return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.parse.failed", "file", error ?? "无法解析 SCL")]);

        return Results.Ok(new Iec61850SclParseResult(document.IedNames, document.Attributes, 0));
    }
}
