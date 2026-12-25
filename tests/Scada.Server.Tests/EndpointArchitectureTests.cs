using System.Runtime.CompilerServices;

namespace Scada.Server.Tests;

/// <summary>
/// P1-1 结构门禁：大型端点文件只负责路由、绑定和 HTTP 映射；规则与业务逻辑放到模块内独立类型。
/// </summary>
public sealed class EndpointArchitectureTests
{
    public static TheoryData<string, string, string> Modules => new()
    {
        { "Quality", "QualityEndpointRegistration.cs", "QualityEndpoints.cs" },
        { "Control", "ControlEndpointRegistration.cs", "ControlEndpoints.cs" },
        { "Recipes", "RecipeEndpointRegistration.cs", "RecipeEndpoints.cs" },
        { "Oee", "OeeEndpointRegistration.cs", "OeeEndpoints.cs" },
        { "Screens", "ScreenEndpointRegistration.cs", "ScreenEndpoints.cs" },
        { "Assets", "AssetEndpointRegistration.cs", "AssetEndpoints.cs" },
        { "Traceability", "TraceabilityEndpointRegistration.cs", "TraceabilityEndpoints.cs" },
        { "Devices", "DeviceEndpointRegistration.cs", "DeviceEndpoints.cs" }
    };

    [Theory]
    [MemberData(nameof(Modules))]
    public void LargeEndpointFilesAreReplacedByThinRegistration(string module, string registrationFile, string legacyFile)
    {
        var server = Path.Combine(FindRoot(), "src", "Scada.Server");
        var legacy = Path.Combine(server, "Endpoints", legacyFile);
        Assert.False(File.Exists(legacy), $"旧的大型端点文件仍存在：{legacy}");

        var registrationPath = Path.Combine(server, module, registrationFile);
        Assert.True(File.Exists(registrationPath), $"缺少模块注册文件：{registrationPath}");
        var text = File.ReadAllText(registrationPath);
        Assert.True(text.Length < 12_000, $"{registrationFile} 应保持轻量，当前 {text.Length} 字节");
        Assert.DoesNotContain("DbContext", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AsNoTracking", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveChangesAsync", text, StringComparison.Ordinal);
        Assert.DoesNotContain("JsonSerializer", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Quality", "Validators", "QualityInspectionRules.cs")]
    [InlineData("Control", "Validators", "ControlRules.cs")]
    [InlineData("Recipes", "Validators", "RecipeRules.cs")]
    [InlineData("Oee", "Validators", "OeeRules.cs")]
    [InlineData("Screens", "Validators", "ScreenReferenceRules.cs")]
    [InlineData("Assets", "Validators", "AssetRules.cs")]
    [InlineData("Traceability", "Validators", "TraceabilityRules.cs")]
    [InlineData("Devices", "Validators", "DeviceRules.cs")]
    public void BusinessRulesDoNotDependOnHttp(string module, string folder, string file)
    {
        var path = Path.Combine(FindRoot(), "src", "Scada.Server", module, folder, file);
        Assert.True(File.Exists(path), $"缺少规则文件：{path}");
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("HttpContext", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.AspNetCore", text, StringComparison.Ordinal);
        Assert.DoesNotContain("IResult", text, StringComparison.Ordinal);
    }

    private static string FindRoot([CallerFilePath] string source = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(source), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }
}
