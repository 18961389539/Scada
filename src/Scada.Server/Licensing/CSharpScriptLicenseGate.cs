using Scada.Core.Licensing;
using Scada.Engine.Calculations;

namespace Scada.Server.Licensing;

// 试用包含全部功能位。已激活的授权必须带 csharp-scripts，且写控制能力未被许可处置拒绝。
internal sealed class CSharpScriptLicenseGate(LicenseService license) : ICSharpScriptLicense
{
    public bool AllowsCSharp =>
        license.Allows(LicenseCapability.WriteControl) && license.Current.Features.Contains(LicenseFeatures.CSharpScripts);
}
