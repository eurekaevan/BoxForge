using BoxForge.Exceptions;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace BoxForge.Configuration;

internal static class ProfileConfiguration
{
    private static readonly string[] Sections = ["log", "features", "dns", "route", "tuning", "privacy", "platforms"];
    private static readonly string[] LegacyKeys =
        ["Tailscale", "TailscaleEnabled", "TailscaleAndroidEnabled", "SingboxApi"];

    internal static bool IsProfileSection(string key) => Sections.Contains(key, StringComparer.OrdinalIgnoreCase);

    internal static BoxForgeProfile ResolveProfile(IConfiguration configuration)
    {
        foreach (string key in LegacyKeys)
            if (configuration.GetSection(key).Exists()) throw new ProfileValidationException("profile.host", $"配置键 '{key}' 已删除，请使用 profile 路径。");
        if (configuration.GetSection("Profile").GetChildren().Any())
            throw new ProfileValidationException("profile.host", "Profile 只接受文件路径，不能包含子键。");
        var profile = BoxForgeProfile.Load(configuration["Profile"]);
        var values = configuration.AsEnumerable().Where(pair => pair.Value is not null
            && IsProfileSection(pair.Key.Split(':')[0])).ToArray();
        if (values.Length == 0) return profile;
        var patch = new JsonObject();
        var setPaths = new HashSet<string>(StringComparer.Ordinal);
        JsonTypeInfo schema = BuiltInProfile.JsonOptions.GetTypeInfo(typeof(BuiltInProfile));
        foreach (var (key, value) in values)
        {
            string[] path = key.Split(':');
            Set(patch, schema, path, value!, "profile.host", setPaths);
        }
        return profile.ApplyOverrides(patch, "profile.host");
    }

    private static JsonNode? Parse(string value, JsonPropertyInfo property)
    {
        Type type = property.PropertyType;
        if (type == typeof(string))
            return property.IsSetNullable && value.Trim() == "null" ? null : JsonValue.Create(value);
        if ((type == typeof(bool) || type == typeof(bool?)) && bool.TryParse(value, out bool boolean))
            return JsonValue.Create(boolean);
        try { return JsonNode.Parse(value); }
        catch (JsonException) { return JsonValue.Create(value); }
    }

    private static void Set(JsonObject target, JsonTypeInfo schema, ReadOnlySpan<string> path, string value,
        string currentPath, HashSet<string> setPaths)
    {
        string segment = path[0];
        var property = schema.Properties.SingleOrDefault(property => property.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
            ?? throw new ProfileValidationException(currentPath + "[unknown]", $"{currentPath}: 配置路径不是已声明的 profile 键。");
        string key = property.Name;
        string fieldPath = currentPath + "." + key;
        if (key == "platforms")
        {
            if (path.Length < 3 || !Enum.TryParse<BoxForge.Models.TargetPlatform>(path[1], true, out var platform) || !Enum.IsDefined(platform)
                || !path[1].Equals(platform.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new ProfileValidationException(fieldPath + "[unknown]", $"{fieldPath}: platforms 宿主配置必须指定目标平台及其字段。");
            string platformName = platform.ToString();
            string platformPath = fieldPath + "." + platformName;
            if (path[2].Equals("platforms", StringComparison.OrdinalIgnoreCase))
                throw new ProfileValidationException(platformPath, $"{platformPath}: 平台层不能包含嵌套 platforms。");
            var platforms = target[key] as JsonObject;
            if (platforms is null) target[key] = platforms = new JsonObject();
            var layer = platforms[platformName] as JsonObject;
            if (layer is null) platforms[platformName] = layer = new JsonObject();
            Set(layer, schema, path[2..], value, platformPath, setPaths);
            return;
        }
        if (path.Length == 1)
        {
            if (target.ContainsKey(key)) throw new ProfileValidationException(fieldPath, $"{fieldPath}: 配置不能同时设置对象与其子字段。");
            setPaths.Add(fieldPath);
            target[key] = Parse(value, property);
            return;
        }
        JsonTypeInfo childSchema = BuiltInProfile.JsonOptions.GetTypeInfo(property.PropertyType);
        if (childSchema.Kind != JsonTypeInfoKind.Object)
            throw new ProfileValidationException(fieldPath, $"{fieldPath}: 宿主配置必须直接设置标量或完整数组操作。");
        if (setPaths.Contains(fieldPath) || (target.TryGetPropertyValue(key, out var existing) && existing is not JsonObject))
            throw new ProfileValidationException(fieldPath, $"{fieldPath}: 配置不能同时设置对象与其子字段。");
        var child = existing as JsonObject ?? new JsonObject();
        if (existing is null) target[key] = child;
        Set(child, childSchema, path[1..], value, fieldPath, setPaths);
    }
}
