using BoxForge.Exceptions;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoxForge.Models;

namespace BoxForge.Configuration;

/// <summary>An immutable configuration document with source-major per-platform layers.</summary>
public sealed class BoxForgeProfile
{
    private readonly BuiltInProfile rootData;
    private readonly ImmutableDictionary<TargetPlatform, BuiltInProfile> platformData;
    private readonly ImmutableDictionary<TargetPlatform, ResolvedProfile> resolvedPlatforms;

    internal BoxForgeProfile(BuiltInProfile data, string origin = "profile.document")
    {
        rootData = data with { Platforms = ImmutableDictionary<TargetPlatform, JsonElement>.Empty };
        try { _ = ResolvedProfile.ValidateDefinitions(rootData, validateReferences: false); }
        catch (ProfileValidationException ex) { throw ex.AtOrigin(origin); }

        var docs = ImmutableDictionary.CreateBuilder<TargetPlatform, BuiltInProfile>();
        var resolved = ImmutableDictionary.CreateBuilder<TargetPlatform, ResolvedProfile>();
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            BuiltInProfile selected = rootData;
            if (data.Platforms.TryGetValue(platform, out var patch))
            {
                string path = $"profile.platforms.{platform}";
                selected = ProfileOverlay.Apply(selected, ReadLayer(patch, path), path, structureValidated: true);
            }
            docs.Add(platform, selected);
            resolved.Add(platform, CreateResolved(selected, platform));
        }
        platformData = docs.ToImmutable();
        resolvedPlatforms = resolved.ToImmutable();
    }

    private BoxForgeProfile(
        BuiltInProfile rootData,
        ImmutableDictionary<TargetPlatform, BuiltInProfile> platformData,
        ImmutableDictionary<TargetPlatform, ResolvedProfile> resolvedPlatforms)
    {
        this.rootData = rootData;
        this.platformData = platformData;
        this.resolvedPlatforms = resolvedPlatforms;
    }

    public static BoxForgeProfile Default { get; } = new(BuiltInProfile.Default);

    public LogProfile Log => rootData.Log;
    public FeaturesProfile Features => rootData.Features;
    public DnsProfile Dns => rootData.Dns;
    public RouteProfile Route => rootData.Route;
    public TuningProfile Tuning => rootData.Tuning;
    public PrivacyProfile Privacy => rootData.Privacy;
    public ImmutableArray<ServiceDefinition> Services => rootData.Route.Services;

    public ResolvedProfile Resolve(TargetPlatform platform, JsonObject? request = null)
    {
        if (!Enum.IsDefined(platform)) throw new ArgumentOutOfRangeException(nameof(platform));
        return request is null ? resolvedPlatforms[platform] : ResolveCore(platform, SnapshotRequest(request));
    }

    internal Dictionary<TargetPlatform, ResolvedProfile> ResolvePlatforms(
        IEnumerable<TargetPlatform> platforms, JsonObject? request)
    {
        JsonObject? patch = request is null ? null : SnapshotRequest(request);
        ImmutableDictionary<TargetPlatform, JsonObject>? requestLayers = null;
        return platforms.ToDictionary(platform => platform,
            platform => patch is null ? Resolve(platform) : ResolveCore(platform, patch, ref requestLayers));
    }

    private static JsonObject SnapshotRequest(JsonObject request)
    {
        try { return ProfileOverlay.Snapshot(request); }
        catch (ProfileValidationException ex) { throw ex.AtOrigin("profile.request"); }
        catch (JsonException ex) { throw new ProfileValidationException("profile", "profile: 字段类型无效、缺失必填字段或存在未知字段。", ex); }
    }

    private ResolvedProfile ResolveCore(TargetPlatform platform, JsonObject request)
    {
        ImmutableDictionary<TargetPlatform, JsonObject>? requestLayers = null;
        return ResolveCore(platform, request, ref requestLayers);
    }

    private ResolvedProfile ResolveCore(TargetPlatform platform, JsonObject request,
        ref ImmutableDictionary<TargetPlatform, JsonObject>? requestLayers)
    {
        try
        {
            JsonObject working = ProfileOverlay.SerializeToObject(platformData[platform]);
            ProfileOverlay.MergeObject(working, request, "profile.request", structureValidated: false);
            // Preserve root-error precedence while validating all request platform layers only once.
            requestLayers ??= ReadPlatformObjects(request, "profile.request");
            if (requestLayers.TryGetValue(platform, out var platformPatch))
                ProfileOverlay.MergeObject(working, platformPatch, $"profile.request.platforms.{platform}", structureValidated: true);
            BuiltInProfile selected = ProfileOverlay.DeserializeRoot(working, "profile.request");
            return CreateResolved(selected, platform);
        }
        catch (JsonException ex) { throw new ProfileValidationException("profile", "profile: 字段类型无效、缺失必填字段或存在未知字段。", ex); }
    }

    private static ResolvedProfile CreateResolved(BuiltInProfile selected, TargetPlatform platform)
    {
        try { return new ResolvedProfile(selected, platform); }
        catch (ProfileValidationException ex) { throw ex.AtOrigin($"profile.effective.{platform}"); }
    }

    private static JsonObject ReadLayer(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ProfileValidationException(path, "profile.platforms: 平台层必须为对象。");
        return ReadLayer(value.Deserialize<JsonObject>()!, path);
    }

    private static JsonObject ReadLayer(JsonObject layer, string path)
    {
        if (layer.ContainsKey("platforms"))
            throw new ProfileValidationException(path, "profile.platforms: 平台层不能包含嵌套 platforms。");
        ProfileOverlay.ValidateStructure(layer, typeof(BuiltInProfile), path);
        return layer;
    }

    private static ImmutableDictionary<TargetPlatform, JsonObject> ReadPlatformObjects(JsonObject patch, string path)
    {
        if (!patch.TryGetPropertyValue("platforms", out var value)) return ImmutableDictionary<TargetPlatform, JsonObject>.Empty;
        if (value is not JsonObject platforms) throw new ProfileValidationException(path + ".platforms", "profile.platforms: 必须为对象。");
        var result = ImmutableDictionary.CreateBuilder<TargetPlatform, JsonObject>();
        foreach (var (name, layer) in platforms)
        {
            if (!Enum.TryParse<TargetPlatform>(name, out var platform) || !Enum.IsDefined(platform) || platform.ToString() != name)
                throw new ProfileValidationException(path + ".platforms[unknown]", "profile.platforms: 必须引用目标平台且平台层必须为对象。");
            string layerPath = path + ".platforms." + name;
            if (layer is not JsonObject body)
                throw new ProfileValidationException(layerPath, "profile.platforms: 平台层必须为对象。");
            result.Add(platform, ReadLayer(body, layerPath));
        }
        return result.ToImmutable();
    }

    public static BoxForgeProfile Load(string? path)
    {
        if (path is null) return Default;
        if (string.IsNullOrWhiteSpace(path))
            throw new ProfileValidationException("profile.file", "profile: 文件路径不能为空。");
        try
        {
            using var source = File.OpenRead(path);
            return Load(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProfileValidationException("profile.file", "profile: 无法读取覆盖文件，请检查路径和文件权限。", ex);
        }
    }

    internal static BoxForgeProfile Load(Stream source)
    {
        try { return Default.ApplyOverrides(ProfileOverlay.Read(source), "profile.file"); }
        catch (ProfileValidationException ex) when (ex.Diagnostics[0].Path == "profile") { throw ex.AtOrigin("profile.file"); }
        catch (JsonException ex) { throw new ProfileValidationException("profile.file", "profile: 覆盖文件必须是有效 JSON。", ex); }
    }

    public BoxForgeProfile ApplyOverrides(JsonObject overlay) => ApplyOverrides(overlay, "profile.overlay");

    internal BoxForgeProfile ApplyOverrides(JsonObject overlay, string origin)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        try
        {
            JsonObject patch = ProfileOverlay.Snapshot(overlay);
            BuiltInProfile nextRoot = ProfileOverlay.Apply(rootData, patch, origin, structureValidated: false);
            try { _ = ResolvedProfile.ValidateDefinitions(nextRoot, validateReferences: false); }
            catch (ProfileValidationException ex) { throw ex.AtOrigin(origin); }

            ImmutableDictionary<TargetPlatform, JsonObject> addedLayers = ReadPlatformObjects(patch, origin);
            var nextPlatformDocs = ImmutableDictionary.CreateBuilder<TargetPlatform, BuiltInProfile>();
            var nextResolved = ImmutableDictionary.CreateBuilder<TargetPlatform, ResolvedProfile>();
            foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
            {
                JsonObject working = ProfileOverlay.SerializeToObject(platformData[platform]);
                ProfileOverlay.MergeObject(working, patch, origin, structureValidated: true);
                if (addedLayers.TryGetValue(platform, out var platformPatch))
                    ProfileOverlay.MergeObject(working, platformPatch, $"{origin}.platforms.{platform}", structureValidated: true);
                BuiltInProfile selected = ProfileOverlay.DeserializeRoot(working, origin);
                nextPlatformDocs.Add(platform, selected);
                nextResolved.Add(platform, CreateResolved(selected, platform));
            }
            return new BoxForgeProfile(nextRoot, nextPlatformDocs.ToImmutable(), nextResolved.ToImmutable());
        }
        catch (ProfileValidationException ex) when (ex.Diagnostics[0].Path == "profile") { throw ex.AtOrigin(origin); }
        catch (JsonException ex) { throw new ProfileValidationException("profile", "profile: 字段类型无效、缺失必填字段或存在未知字段。", ex); }
    }

    public string ToResolvedJson()
    {
        var platforms = Enum.GetValues<TargetPlatform>().ToImmutableDictionary(platform => platform,
            platform => Resolve(platform).ToPlatformSnapshot());
        return JsonSerializer.Serialize(rootData with { Platforms = platforms }, BuiltInProfile.SnapshotJsonOptions);
    }
}
