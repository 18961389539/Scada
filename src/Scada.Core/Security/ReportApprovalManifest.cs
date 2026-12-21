using System.Text.Json;
using Scada.Core.Entities;

namespace Scada.Core.Security;

// 报表电子签名审批的签名清单：绑定报表文件哈希与签名内容；字段顺序固定，在线验证与恢复演练/离线抽查共用同一份构造逻辑。
public static class ReportApprovalManifest
{
    public static string Build(ReportApproval approval, ReportRun run) => JsonSerializer.Serialize(new
    {
        type = "scada.report.esign/v1", runId = run.Id, run.TemplateName, run.PeriodKey, run.Version, run.XlsxSha256, run.PdfSha256,
        step = approval.Step, decision = approval.Decision, userId = approval.UserId, userName = approval.UserName, displayName = approval.DisplayName,
        reason = approval.Reason, ts = approval.Ts
    });

    public static bool Matches(ReportApproval approval, ReportRun run) =>
        string.Equals(approval.ManifestJson, Build(approval, run), StringComparison.Ordinal);
}