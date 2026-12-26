using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scada.ScriptWorker;

/// <summary>
/// 脚本编译期策略表，是 OS 级隔离之外的第一道硬边界：默认禁止网络、文件系统、
/// 进程/原生互操作、反射与动态代码加载。它不替代低权限账户、Job Object/systemd cgroup；
/// 策略表带基础版本并叠加部署下发的 DeniedTypes/DeniedNamespaces，策略版本会写入编译缓存键。
/// </summary>
internal static class ScriptPolicy
{
    public static void Analyze(SyntaxNode root, SemanticModel model, ScriptDiagnosticBag bag,
        IReadOnlyCollection<string>? deniedTypes = null, IReadOnlyCollection<string>? deniedNamespaces = null)
    {
        foreach (var node in root.DescendantNodes())
        {
            if (node is UnsafeStatementSyntax or PointerTypeSyntax or FunctionPointerTypeSyntax
                or StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax)
                bag.Add("unsafe code is not allowed in scripts.", node);
            if (node is MethodDeclarationSyntax method && method.Modifiers.Any(SyntaxKind.ExternKeyword)
                || node is LocalFunctionStatementSyntax local && local.Modifiers.Any(SyntaxKind.ExternKeyword))
                bag.Add("extern methods and DllImport are not allowed in scripts.", node);
            if (node is AttributeSyntax attribute && IsNativeInteropAttribute(attribute, model))
                bag.Add("DllImport is not allowed in scripts.", node);
            if (bag.Full) return;
            var symbol = model.GetSymbolInfo(node).Symbol;
            if (symbol is not null && Forbidden(symbol, deniedTypes, deniedNamespaces))
                bag.Add("This API is outside the script sandbox.", node);
            // typeof(T) / dynamic 有时没有普通调用符号：同时检查语义类型，封死 Type/Expression 反射链。
            var type = model.GetTypeInfo(node).Type;
            if (type?.TypeKind == TypeKind.Dynamic
                || node is IdentifierNameSyntax { IsVar: false } identifier && identifier.Identifier.ValueText == "dynamic")
            {
                bag.Add("dynamic is not allowed in scripts.", node);
                continue;
            }
            if (symbol is null && type is not null && Forbidden(type, deniedTypes, deniedNamespaces))
                bag.Add("This API is outside the script sandbox.", node);
        }
    }

    private static bool IsNativeInteropAttribute(AttributeSyntax attribute, SemanticModel model)
    {
        var name = attribute.Name.ToString();
        if (name.Contains("DllImport", StringComparison.Ordinal) || name.Contains("LibraryImport", StringComparison.Ordinal))
            return true;
        var symbol = model.GetSymbolInfo(attribute).Symbol?.ContainingType
            ?? model.GetTypeInfo(attribute).Type;
        return symbol?.ToDisplayString() is "System.Runtime.InteropServices.DllImportAttribute"
            or "System.Runtime.InteropServices.LibraryImportAttribute";
    }

    // 按"成员 + 类型 + 命名空间"三级判断：Console/Type/Activator 是类型而不是命名空间，
    // 只查命名空间会漏掉它们（System 命名空间显然不能整体禁掉）。
    public static bool Forbidden(ISymbol symbol, IReadOnlyCollection<string>? deniedTypes = null, IReadOnlyCollection<string>? deniedNamespaces = null)
    {
        // Environment 禁进程终止、环境改写与工作目录切换；只读环境变量保留给诊断
        // （Worker 的环境本身已被宿主清空，见 CSharpScriptHost 的 start.Environment）。
        if (symbol is IMethodSymbol method)
        {
            var owner = method.ContainingType.ToDisplayString();
            if (owner == "System.Environment" && method.Name is "Exit" or "FailFast" or "SetEnvironmentVariable"
                or "set_CurrentDirectory" or "get_CurrentDirectory") return true;
            // object.GetType 是绕过 System.Reflection 命名空间禁表的一条常见路径。
            if (owner == "System.Object" && method.Name is "GetType" or "MemberwiseClone") return true;
            if (owner == "System.Type") return true;
            if (owner == "System.Delegate" && method.Name is "DynamicInvoke" or "get_Method" or "get_Target") return true;
            if (owner == "System.IO.Path" && method.Name == "GetTempFileName") return true;
            if (owner == "System.Threading.Thread" && method.Name == "Start") return true;
        }
        if (symbol is IPropertySymbol property && property.ContainingType.ToDisplayString() is "System.Type" or "System.Delegate"
            && (property.ContainingType.ToDisplayString() != "System.Delegate" || property.Name is "Method" or "Target")) return true;
        for (var current = symbol; current is not null; current = current.ContainingSymbol)
        {
            if (current is INamespaceSymbol { IsGlobalNamespace: false } space
                && (ForbiddenNamespace(space.ToDisplayString()) || MatchesNamespace(space.ToDisplayString(), deniedNamespaces))) return true;
            if (current is INamedTypeSymbol type
                && (ForbiddenType(type.ToDisplayString()) || MatchesType(type.ToDisplayString(), deniedTypes))) return true;
        }
        return false;
    }

    private static bool MatchesNamespace(string name, IReadOnlyCollection<string>? denied)
    {
        if (denied is null || denied.Count == 0) return false;
        foreach (var item in denied)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var normalized = item.Trim();
            if (string.Equals(name, normalized, StringComparison.Ordinal)
                || name.StartsWith(normalized + ".", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool MatchesType(string name, IReadOnlyCollection<string>? denied)
    {
        if (denied is null || denied.Count == 0) return false;
        foreach (var item in denied)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            if (string.Equals(name, item.Trim(), StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool ForbiddenNamespace(string name) =>
        name is "System.Diagnostics" or "System.Security" or "System.Reflection" or "Microsoft.Win32"
            or "System.Runtime.CompilerServices" or "System.Runtime.InteropServices" or "System.Runtime.Loader"
            or "System.Net" or "System.IO.Ports" or "System.IO.Pipes" or "System.IO.MemoryMappedFiles"
            or "System.IO.IsolatedStorage" or "System.IO.Compression" or "System.IO.Enumeration"
            or "System.Linq.Expressions" or "System.Xml" or "Microsoft.CSharp" or "Microsoft.CodeAnalysis"
            or "Microsoft.VisualBasic" or "System.Media" or "System.Drawing"
        || name.StartsWith("System.Diagnostics.", StringComparison.Ordinal)
        || name.StartsWith("System.Reflection.", StringComparison.Ordinal)
        || name.StartsWith("System.Security.", StringComparison.Ordinal)
        || name.StartsWith("System.Runtime.InteropServices", StringComparison.Ordinal)
        || name.StartsWith("System.Runtime.Loader", StringComparison.Ordinal)
        || name.StartsWith("System.Runtime.CompilerServices", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
        || name.StartsWith("System.Net.", StringComparison.Ordinal)
        || name.StartsWith("System.IO.Compression.", StringComparison.Ordinal)
        || name.StartsWith("System.IO.Enumeration.", StringComparison.Ordinal)
        || name.StartsWith("System.IO.Ports.", StringComparison.Ordinal)
        || name.StartsWith("System.IO.Pipes.", StringComparison.Ordinal)
        || name.StartsWith("System.IO.MemoryMappedFiles.", StringComparison.Ordinal)
        || name.StartsWith("System.IO.IsolatedStorage.", StringComparison.Ordinal)
        || name.StartsWith("System.Linq.Expressions.", StringComparison.Ordinal)
        || name.StartsWith("System.Xml.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.CSharp.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.VisualBasic.", StringComparison.Ordinal)
        || name.StartsWith("System.Media.", StringComparison.Ordinal)
        || name.StartsWith("System.Drawing.", StringComparison.Ordinal);

    // Console 能拿到原始标准流：即使协议已改走独立管道，也没必要让脚本阻塞在无人读取的 stdout 上。
    // System.IO 仍允许 MemoryStream / Path 等内存与路径字符串 API；禁止的是会碰磁盘的类型。
    private static bool ForbiddenType(string name) => name is "System.Console"
        or "System.Type" or "System.Activator" or "System.AppDomain"
        or "System.IO.File" or "System.IO.Directory" or "System.IO.FileInfo" or "System.IO.DirectoryInfo"
        or "System.IO.FileSystemInfo" or "System.IO.StreamReader" or "System.IO.StreamWriter"
        or "System.IO.FileStream" or "System.IO.FileSystemWatcher" or "System.IO.DriveInfo"
        or "System.IO.RandomAccess" or "System.IO.FileSystemAclExtensions";
}
