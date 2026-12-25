using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scada.Core.Models;

/// <summary>内嵌 JSON Schema 校验失败的位置与原因；Path 使用 JSON 风格路径（如 $.nodes[0].id）。</summary>
public sealed record ScreenSchemaViolation(string Path, string Message);

/// <summary>
/// 对 <see cref="ScreenDocumentSchema.Json"/> 使用的 Draft 2020-12 关键字做本地校验。
/// 只实现内嵌 Schema 实际使用的关键字（type/required/properties/additionalProperties/items/
/// enum/const/min/max/minLength/maxLength/pattern/minItems/maxItems/minProperties/maxProperties/oneOf/$ref），
/// 避免为了组态画面结构校验引入额外运行时依赖。
/// </summary>
public static class ScreenDocumentSchemaValidator
{
    private static readonly Lazy<JsonObject> Schema = new(
        () => JsonNode.Parse(ScreenDocumentSchema.Json)!.AsObject(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly ConcurrentDictionary<string, Regex> PatternCache = new(StringComparer.Ordinal);
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    public static IReadOnlyList<ScreenSchemaViolation> Validate(JsonNode? document)
    {
        var violations = new List<ScreenSchemaViolation>();
        var root = Schema.Value;
        var definitions = root["$defs"] as JsonObject ?? new JsonObject();
        ValidateNode(document, root, "$", definitions, violations, 0);
        return violations;
    }

    public static IReadOnlyList<ScreenSchemaViolation> ValidateJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [new("$", "文档不能为空")];
        try
        {
            return Validate(JsonNode.Parse(json));
        }
        catch (JsonException ex)
        {
            return [new("$", "JSON 无法解析：" + ex.Message)];
        }
    }

    private static void ValidateNode(
        JsonNode? instance,
        JsonObject schema,
        string path,
        JsonObject definitions,
        List<ScreenSchemaViolation> violations,
        int depth)
    {
        if (depth > 64)
        {
            violations.Add(new(path, "配置嵌套层级过深"));
            return;
        }

        if (schema["$ref"] is JsonValue referenceValue && referenceValue.TryGetValue<string>(out var reference))
        {
            if (TryResolveReference(definitions, reference, out var target))
                ValidateNode(instance, target!, path, definitions, violations, depth + 1);
            else
                violations.Add(new(path, $"Schema 引用无法解析：{reference}"));
        }

        if (schema.ContainsKey("type") && schema["type"] is { } typeNode
            && !MatchesType(instance, typeNode, out var expectedType))
        {
            violations.Add(new(path, $"类型必须为 {expectedType}，实际为 {DescribeType(instance)}"));
            return;
        }

        if (schema.ContainsKey("const") && !JsonEquals(instance, schema["const"]))
            violations.Add(new(path, $"取值必须等于 {schema["const"]?.ToJsonString() ?? "null"}"));

        if (schema["enum"] is JsonArray allowed && !allowed.Any(candidate => JsonEquals(instance, candidate)))
            violations.Add(new(path, "取值不在允许的枚举中"));

        ValidateScalar(instance, schema, path, violations);

        if (instance is JsonArray array)
            ValidateArray(array, schema, path, definitions, violations, depth);
        else if (instance is JsonObject obj)
            ValidateObject(obj, schema, path, definitions, violations, depth);

        if (schema["oneOf"] is JsonArray branches)
            ValidateOneOf(instance, branches, path, definitions, violations, depth);
    }

    private static void ValidateScalar(
        JsonNode? instance, JsonObject schema, string path, List<ScreenSchemaViolation> violations)
    {
        if (instance is JsonValue value && value.GetValueKind() == JsonValueKind.Number
            && TryNumber(instance, out var number))
        {
            if (schema["minimum"] is JsonValue minimumValue && minimumValue.TryGetValue<double>(out var minimum)
                && number < minimum)
                violations.Add(new(path, $"数值不能小于 {FormatNumber(minimum)}"));
            if (schema["maximum"] is JsonValue maximumValue && maximumValue.TryGetValue<double>(out var maximum)
                && number > maximum)
                violations.Add(new(path, $"数值不能大于 {FormatNumber(maximum)}"));
        }

        if (instance is JsonValue textValue && textValue.TryGetValue<string>(out var text))
        {
            if (schema["minLength"] is JsonValue minLengthValue && minLengthValue.TryGetValue<int>(out var minLength)
                && text.Length < minLength)
                violations.Add(new(path, $"字符串长度不能小于 {minLength}"));
            if (schema["maxLength"] is JsonValue maxLengthValue && maxLengthValue.TryGetValue<int>(out var maxLength)
                && text.Length > maxLength)
                violations.Add(new(path, $"字符串长度不能超过 {maxLength}"));
            if (schema["pattern"] is JsonValue patternValue && patternValue.TryGetValue<string>(out var pattern))
            {
                var regex = PatternCache.GetOrAdd(pattern, static value =>
                    new Regex(value, RegexOptions.CultureInvariant, PatternTimeout));
                try
                {
                    if (!regex.IsMatch(text))
                        violations.Add(new(path, "字符串格式不符合 Schema 约束"));
                }
                catch (RegexMatchTimeoutException)
                {
                    violations.Add(new(path, "字符串格式校验超时"));
                }
            }
        }
    }

    private static void ValidateArray(
        JsonArray array,
        JsonObject schema,
        string path,
        JsonObject definitions,
        List<ScreenSchemaViolation> violations,
        int depth)
    {
        if (schema["minItems"] is JsonValue minItemsValue && minItemsValue.TryGetValue<int>(out var minItems)
            && array.Count < minItems)
            violations.Add(new(path, $"数组元素不能少于 {minItems} 个"));
        if (schema["maxItems"] is JsonValue maxItemsValue && maxItemsValue.TryGetValue<int>(out var maxItems)
            && array.Count > maxItems)
            violations.Add(new(path, $"数组元素不能超过 {maxItems} 个"));
        if (schema["items"] is JsonObject itemSchema)
        {
            for (var index = 0; index < array.Count; index++)
                ValidateNode(array[index], itemSchema, $"{path}[{index}]", definitions, violations, depth + 1);
        }
    }

    private static void ValidateObject(
        JsonObject obj,
        JsonObject schema,
        string path,
        JsonObject definitions,
        List<ScreenSchemaViolation> violations,
        int depth)
    {
        if (schema["minProperties"] is JsonValue minPropertiesValue
            && minPropertiesValue.TryGetValue<int>(out var minProperties) && obj.Count < minProperties)
            violations.Add(new(path, $"对象属性不能少于 {minProperties} 个"));
        if (schema["maxProperties"] is JsonValue maxPropertiesValue
            && maxPropertiesValue.TryGetValue<int>(out var maxProperties) && obj.Count > maxProperties)
            violations.Add(new(path, $"对象属性不能超过 {maxProperties} 个"));

        if (schema["required"] is JsonArray required)
        {
            foreach (var item in required)
            {
                if (item is not JsonValue requiredValue || !requiredValue.TryGetValue<string>(out var property)) continue;
                if (!TryGetProperty(obj, property, out _, out _))
                    violations.Add(new(Append(path, property), "缺少必填属性"));
            }
        }

        var properties = schema["properties"] as JsonObject;
        if (properties is not null)
        {
            foreach (var (name, childSchemaNode) in properties)
            {
                if (!TryGetProperty(obj, name, out var actualName, out var child) || childSchemaNode is not JsonObject childSchema) continue;
                ValidateNode(child, childSchema, Append(path, actualName), definitions, violations, depth + 1);
            }
        }

        bool IsDeclared(string name) => properties is not null
            && properties.Any(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase));

        if (schema["additionalProperties"] is JsonValue additionalFlag
            && additionalFlag.TryGetValue<bool>(out var allowAdditional) && !allowAdditional)
        {
            foreach (var (name, _) in obj)
                if (!IsDeclared(name))
                    violations.Add(new(Append(path, name), "不允许的额外属性"));
        }
        else if (schema["additionalProperties"] is JsonObject additionalSchema)
        {
            foreach (var (name, child) in obj)
                if (!IsDeclared(name))
                    ValidateNode(child, additionalSchema, Append(path, name), definitions, violations, depth + 1);
        }
    }

    // JSON Schema 属性名通常区分大小写，但历史版本有使用默认 PascalCase 序列化落库的文档，
    // 读取兼容期内按不区分大小写匹配属性名，迁移/重写后统一输出 camelCase。
    private static bool TryGetProperty(JsonObject obj, string name, out string actualName, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            actualName = name;
            return true;
        }
        foreach (var (key, child) in obj)
        {
            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) continue;
            actualName = key;
            value = child;
            return true;
        }
        actualName = name;
        value = null;
        return false;
    }

    private static void ValidateOneOf(
        JsonNode? instance,
        JsonArray branches,
        string path,
        JsonObject definitions,
        List<ScreenSchemaViolation> violations,
        int depth)
    {
        var matches = 0;
        string? hint = null;
        foreach (var branch in branches.OfType<JsonObject>())
        {
            var branchViolations = new List<ScreenSchemaViolation>();
            ValidateNode(instance, branch, path, definitions, branchViolations, depth + 1);
            if (branchViolations.Count == 0)
            {
                matches++;
                continue;
            }
            hint ??= branchViolations[0].Message;
        }
        if (matches != 1)
            violations.Add(new(path, matches == 0 && hint is not null
                ? $"必须匹配一种允许的结构：{hint}"
                : "必须且只能匹配一种允许的结构"));
    }

    private static bool TryResolveReference(JsonObject definitions, string reference, out JsonObject? schema)
    {
        schema = null;
        const string prefix = "#/$defs/";
        if (!reference.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var name = reference[prefix.Length..].Replace("~1", "/", StringComparison.Ordinal)
            .Replace("~0", "~", StringComparison.Ordinal);
        schema = definitions[name] as JsonObject;
        return schema is not null;
    }

    private static bool MatchesType(JsonNode? instance, JsonNode typeSchema, out string expected)
    {
        if (typeSchema is JsonValue value && value.TryGetValue<string>(out var single))
        {
            expected = single;
            return MatchesTypeName(instance, single);
        }
        if (typeSchema is JsonArray union)
        {
            var names = union.OfType<JsonValue>()
                .Select(item => item.TryGetValue<string>(out var name) ? name : null)
                .Where(name => name is not null)
                .Select(name => name!)
                .ToArray();
            expected = names.Length > 0 ? string.Join(" | ", names) : "有效类型";
            return names.Any(name => MatchesTypeName(instance, name));
        }
        expected = "有效类型";
        return true;
    }

    private static bool MatchesTypeName(JsonNode? instance, string type) => type switch
    {
        "null" => instance is null,
        "object" => instance is JsonObject,
        "array" => instance is JsonArray,
        "string" => instance is JsonValue value && value.GetValueKind() == JsonValueKind.String,
        "number" => instance is JsonValue number && number.GetValueKind() == JsonValueKind.Number,
        "integer" => IsInteger(instance),
        "boolean" => instance is JsonValue boolean && boolean.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        _ => false
    };

    private static bool IsInteger(JsonNode? instance)
    {
        if (instance is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return false;
        if (value.TryGetValue<long>(out _)) return true;
        if (value.TryGetValue<decimal>(out var decimalNumber)) return decimal.Truncate(decimalNumber) == decimalNumber;
        return TryNumber(instance, out var number) && Math.Truncate(number) == number;
    }

    private static bool TryNumber(JsonNode? instance, out double number)
    {
        number = 0;
        return instance is JsonValue value && value.GetValueKind() == JsonValueKind.Number
            && value.TryGetValue<double>(out number) && double.IsFinite(number);
    }

    private static string DescribeType(JsonNode? instance)
    {
        if (instance is null) return "null";
        if (instance is JsonObject) return "object";
        if (instance is JsonArray) return "array";
        return instance.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Null => "null",
            _ => "unknown"
        };
    }

    private static bool JsonEquals(JsonNode? left, JsonNode? right)
    {
        if (left is null || right is null) return left is null && right is null;
        if (left is JsonObject leftObject && right is JsonObject rightObject)
        {
            if (leftObject.Count != rightObject.Count) return false;
            foreach (var (name, value) in leftObject)
                if (!rightObject.TryGetPropertyValue(name, out var other) || !JsonEquals(value, other)) return false;
            return true;
        }
        if (left is JsonArray leftArray && right is JsonArray rightArray)
        {
            if (leftArray.Count != rightArray.Count) return false;
            for (var index = 0; index < leftArray.Count; index++)
                if (!JsonEquals(leftArray[index], rightArray[index])) return false;
            return true;
        }
        if (left is not JsonValue leftValue || right is not JsonValue rightValue) return false;
        var leftKind = leftValue.GetValueKind();
        if (leftKind != rightValue.GetValueKind()) return false;
        return leftKind switch
        {
            JsonValueKind.String => leftValue.TryGetValue<string>(out var leftText)
                && rightValue.TryGetValue<string>(out var rightText)
                && string.Equals(leftText, rightText, StringComparison.Ordinal),
            JsonValueKind.Number => TryNumber(left, out var leftNumber) && TryNumber(right, out var rightNumber)
                && leftNumber.Equals(rightNumber),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
            _ => false
        };
    }

    private static string Append(string path, string property) =>
        path == "$" ? $"$.{property}" : $"{path}.{property}";

    private static string FormatNumber(double value) =>
        value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);
}
