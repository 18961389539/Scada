namespace Scada.Core.Models;

/// <summary>
/// 跨模块统一的错误大类：通信、配置、数据质量、业务。
/// 日志聚合、接口错误体与诊断展示共用这一套分类；具体错误码由调用方给出（如 device.name.empty）。
/// </summary>
public enum ScadaErrorCategory
{
    Communication = 0,
    Configuration = 1,
    DataQuality = 2,
    Business = 3,
}

/// <summary>
/// 统一的错误描述：大类 + 稳定错误码 + 可读消息，必要时带字段定位与可重试标记。
/// 只描述错误本身，不绑定 HTTP 状态码或界面文案。
/// </summary>
public sealed record ScadaError(
    ScadaErrorCategory Category,
    string Code,
    string Message,
    string? Field = null,
    bool Retryable = false)
{
    public static ScadaError Communication(string code, string message, bool retryable = true) =>
        new(ScadaErrorCategory.Communication, code, message, Retryable: retryable);

    public static ScadaError Configuration(string code, string message, string? field = null) =>
        new(ScadaErrorCategory.Configuration, code, message, field);

    public static ScadaError DataQuality(string code, string message, string? field = null) =>
        new(ScadaErrorCategory.DataQuality, code, message, field);

    public static ScadaError Business(string code, string message, string? field = null) =>
        new(ScadaErrorCategory.Business, code, message, field);

    /// <summary>接口与 JSON 使用的稳定小写名（随语言与文案变更保持不变）。</summary>
    public string CategoryName => NameOf(Category);

    public static string NameOf(ScadaErrorCategory category) => category switch
    {
        ScadaErrorCategory.Communication => "communication",
        ScadaErrorCategory.Configuration => "configuration",
        ScadaErrorCategory.DataQuality => "data_quality",
        _ => "business",
    };
}