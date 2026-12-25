namespace Scada.Core.Observability;

/// <summary>诊断包扩展点：把当前 Prometheus 文本指标写入 metrics.prom（避免 Engine 反向依赖 Server）。</summary>
public interface IDiagnosticMetricsProvider
{
    Task<string> RenderPrometheusAsync(CancellationToken ct);
}

/// <summary>诊断包扩展贡献者：返回额外的脱敏 JSON/文本文件，由 DiagnosticService 统一打包。</summary>
public interface IDiagnosticBundleContributor
{
    string FileName { get; }
    Task<string> RenderAsync(CancellationToken ct);
}
