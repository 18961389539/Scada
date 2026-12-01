using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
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
            // 上限必须在读正文之前生效。只看 ContentLength 时，chunked 请求没有长度，会一直读进内存。
            .WithMetadata(new RequestSizeLimitAttribute(Iec61850Scl.MaxRequestBytes))
            .WithSummary("Parse an SCD/ICD/CID file offline and list data attributes").MarkReadOnlyQuery();
    }

    private static async Task<IResult> ParseAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        string? xml;
        if (request.HasFormContentType)
        {
            IFormCollection form;
            try
            {
                var options = new FormOptions
                {
                    MultipartBodyLengthLimit = Iec61850Scl.MaxRequestBytes,
                    ValueLengthLimit = Iec61850Scl.MaxRequestBytes,
                    MultipartHeadersLengthLimit = 16 * 1024,
                    BufferBody = false
                };
                request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, options));
                form = await request.ReadFormAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
            {
                return TooLarge();
            }
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
                return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.file.missing", "file", "请上传 SCD、ICD 或 CID 文件")]);
            if (file.Length > Iec61850Scl.MaxXmlBytes) return TooLarge();
            await using var stream = file.OpenReadStream();
            var read = await Iec61850Scl.ReadUtf8LimitedAsync(stream, Iec61850Scl.MaxXmlBytes, cancellationToken);
            if (read.TooLarge) return TooLarge();
            xml = read.Text;
        }
        else
        {
            if (request.ContentLength is > Iec61850Scl.MaxXmlBytes) return TooLarge();
            var read = await Iec61850Scl.ReadUtf8LimitedAsync(request.Body, Iec61850Scl.MaxXmlBytes, cancellationToken);
            if (read.TooLarge) return TooLarge();
            xml = read.Text;
        }

        if (!Iec61850Scl.TryParse(xml ?? "", out var document, out var error))
            return EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.parse.failed", "file", error ?? "无法解析 SCL")]);

        return Results.Ok(new Iec61850SclParseResult(document.IedNames, document.Attributes, document.Truncated));
    }

    private static IResult TooLarge() =>
        EndpointHelpers.ValidationProblem([EndpointHelpers.Issue("scl.file.tooLarge", "file", "SCL 文件过大（最多 8 MB）")]);
}
