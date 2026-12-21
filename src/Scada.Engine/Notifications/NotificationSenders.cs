using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Options;
using Scada.Core.Protocols;

namespace Scada.Engine.Notifications;

// 通道的非敏感参数；敏感值（SMTP 口令、鉴权头的值）单独加密保存，不在这里。
public sealed class NotificationChannelSettings
{
    public string? Host { get; set; }
    public int Port { get; set; } = 25;
    public bool UseSsl { get; set; }
    public string? UserName { get; set; }
    public string? From { get; set; }
    public string? Url { get; set; }
    public string? HeaderName { get; set; }
    // 下游是否按幂等键去重（Webhook/短信网关支持时开启）：重试会带同一 Idempotency-Key / deliveryId。
    public bool SupportsIdempotency { get; set; }
    public int TimeoutMs { get; set; } = 5000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static NotificationChannelSettings Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<NotificationChannelSettings>(string.IsNullOrWhiteSpace(json) ? "{}" : json, Json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    // 各通道发送超时上限：必须小于发件箱抢占期限，避免一次慢发送期间租约过期被另一实例接管而重复发送。
    public static int MaxTimeoutMs(NotificationChannelType type) => type switch
    {
        NotificationChannelType.Email => 120_000,
        _ => 30_000
    };

    public int EffectiveTimeoutMs(NotificationChannelType type) => Math.Clamp(TimeoutMs, 500, MaxTimeoutMs(type));

    public string? Validate(NotificationChannelType type, ScadaSettings? settings = null)
    {
        switch (type)
        {
            case NotificationChannelType.Email:
                if (string.IsNullOrWhiteSpace(Host)) return "邮件通道必须填写 SMTP 服务器";
                if (Port is < 1 or > 65535) return "SMTP 端口无效";
                if (string.IsNullOrWhiteSpace(From) || !MailAddress.TryCreate(From, out _)) return "发件人地址无效";
                if (NotificationOutboundPolicy.ValidateHost(Host, settings) is { } hostError) return hostError;
                break;
            default:
                if (NotificationOutboundPolicy.ValidateHttpUrl(Url, settings) is { } urlError) return urlError;
                break;
        }
        if (!string.IsNullOrWhiteSpace(HeaderName) && !System.Text.RegularExpressions.Regex.IsMatch(HeaderName, "^[A-Za-z0-9-]{1,64}$"))
            return "鉴权头名称无效";
        if (SupportsIdempotency && type == NotificationChannelType.Email)
            return "邮件通道不支持幂等投递";
        if (TimeoutMs < 500 || TimeoutMs > MaxTimeoutMs(type)) return $"超时须在 500～{MaxTimeoutMs(type)} 毫秒之间（须小于发件箱抢占期限）";
        return null;
    }
}

public sealed record NotificationAttachment(string FileName, byte[] Content, string ContentType);
public sealed record NotificationMessage(string Subject, string Body, object Payload)
{
    public IReadOnlyList<NotificationAttachment> Attachments { get; init; } = [];
    // 稳定投递标识：同一事件+动作+渠道+接收方的重试保持相同，用于下游幂等。
    public string? DeliveryKey { get; init; }
}

// 下游明确拒绝（如 HTTP 非 2xx）：请求已到达但未被受理，重试不会造成重复通知。
public sealed class NotificationRejectedException(string message) : Exception(message);

// 可插拔的发送通道：新增短信厂商等只需实现本接口并注册。
public interface INotificationSender
{
    NotificationChannelType Type { get; }
    Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct);
}

public sealed class EmailNotificationSender : INotificationSender
{
    public NotificationChannelType Type => NotificationChannelType.Email;

    public async Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
    {
        if (settings.Validate(NotificationChannelType.Email) is { } emailError) throw new InvalidOperationException(emailError);
        var to = recipients.Where(x => MailAddress.TryCreate(x, out _)).ToList();
        if (to.Count == 0) throw new InvalidOperationException("没有有效的收件邮箱");
        using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.UseSsl, Timeout = settings.EffectiveTimeoutMs(NotificationChannelType.Email), DeliveryMethod = SmtpDeliveryMethod.Network };
        if (!string.IsNullOrWhiteSpace(settings.UserName)) client.Credentials = new NetworkCredential(settings.UserName, secret ?? "");
        using var mail = new MailMessage { From = new MailAddress(settings.From!), Subject = message.Subject, Body = message.Body, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        foreach (var address in to) mail.To.Add(address);
        foreach (var file in message.Attachments)
            mail.Attachments.Add(new Attachment(new MemoryStream(file.Content), file.FileName, file.ContentType));
        await client.SendMailAsync(mail, ct);
    }
}

public abstract class HttpNotificationSender(HttpClient http) : INotificationSender
{
    public abstract NotificationChannelType Type { get; }
    protected abstract object Body(IReadOnlyList<string> recipients, NotificationMessage message);

    public async Task SendAsync(NotificationChannelSettings settings, string? secret, IReadOnlyList<string> recipients, NotificationMessage message, CancellationToken ct)
    {
        if (settings.Validate(Type) is { } httpError) throw new InvalidOperationException(httpError);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.EffectiveTimeoutMs(Type));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Body(recipients, message), NotificationChannelSettings.Json);
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Url) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (!string.IsNullOrWhiteSpace(settings.HeaderName) && !string.IsNullOrEmpty(secret))
            request.Headers.TryAddWithoutValidation(settings.HeaderName, secret);
        // 仅在渠道声明支持幂等时附带稳定投递标识；下游据此对超时后的重试去重。
        if (settings.SupportsIdempotency && !string.IsNullOrEmpty(message.DeliveryKey))
            request.Headers.TryAddWithoutValidation("Idempotency-Key", message.DeliveryKey);
        using var response = await http.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new NotificationRejectedException($"通道返回 HTTP {(int)response.StatusCode}");
    }
}

public sealed class WebhookNotificationSender(HttpClient http) : HttpNotificationSender(http)
{
    public override NotificationChannelType Type => NotificationChannelType.Webhook;
    protected override object Body(IReadOnlyList<string> recipients, NotificationMessage message) => message.Payload;
}

// 通用短信 HTTP 网关适配：POST {"phones":[...],"message":"..."}，鉴权放在自定义头里；厂商格式不同时另写一个 sender。
public sealed class SmsHttpNotificationSender(HttpClient http) : HttpNotificationSender(http)
{
    public override NotificationChannelType Type => NotificationChannelType.SmsHttp;
    protected override object Body(IReadOnlyList<string> recipients, NotificationMessage message) =>
        new { phones = recipients, message = message.Body.Length > 300 ? message.Body[..300] : message.Body, deliveryId = message.DeliveryKey };
}
