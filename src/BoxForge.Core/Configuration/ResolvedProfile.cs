using BoxForge.Exceptions;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Sockets;
using BoxForge.Helpers;
using BoxForge.Models;

namespace BoxForge.Configuration;

/// <summary>A validated, immutable configuration bound to one target platform.</summary>
public sealed class ResolvedProfile
{
    private readonly BuiltInProfile data;
    private readonly ImmutableHashSet<string> reservedTags;

    internal ResolvedProfile(BuiltInProfile data, TargetPlatform platform)
    {
        Platform = platform;
        (Regions, reservedTags) = ValidateDefinitions(data, validateReferences: true);
        this.data = data;
        ValidateSettings();
    }

    public ImmutableArray<RegionDefinition> Regions { get; }
    public LogProfile Log => data.Log;
    public FeaturesProfile Features => data.Features;
    public DnsProfile Dns => data.Dns;
    public RouteProfile Route => data.Route;
    public TuningProfile Tuning => data.Tuning;
    public PrivacyProfile Privacy => data.Privacy;
    public ImmutableArray<ServiceDefinition> Services => data.Route.Services;
    public TargetPlatform Platform { get; }

    internal ImmutableArray<RouteRuleSetProfile> RuleSets => data.Route.RuleSets;
    public bool IsReservedTag(string tag) => reservedTags.Contains(tag);
    public string ToResolvedJson() => JsonSerializer.Serialize(ToPlatformSnapshot(), BuiltInProfile.SnapshotJsonOptions);

    internal JsonElement ToPlatformSnapshot()
    {
        var json = JsonSerializer.SerializeToNode(data, BuiltInProfile.JsonOptions)!.AsObject();
        json.Remove("platforms");
        return JsonSerializer.SerializeToElement(json);
    }

    internal static (ImmutableArray<RegionDefinition> Regions, ImmutableHashSet<string> ReservedTags) ValidateDefinitions(
        BuiltInProfile data, bool validateReferences)
    {
        ValidateUniqueDomains(data.Route.Block.Domain, "profile.route.block.domain", wildcard: false);
        ValidateUniqueDomains(data.Route.Block.DomainSuffix, "profile.route.block.domain_suffix", wildcard: false);
        ValidateUniqueDomains(data.Route.Block.DomainWildcard, "profile.route.block.domain_wildcard", wildcard: true);

        var allow = data.Privacy.StunAllow;
        const string stunPath = "profile.privacy.stun_allow";
        if (!Enum.IsDefined(allow.Outbound))
            throw new ProfileValidationException(stunPath + ".outbound", "profile.privacy.stun_allow.outbound: STUN 出口必须为 Proxy、Direct 或 Route。");
        ValidateUniqueDomains(allow.Domain, stunPath + ".domain");
        ValidateUniqueDomains(allow.DomainSuffix, stunPath + ".domain_suffix");
        var seenCidrs = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < allow.IpCidr.Length; i++)
        {
            if (allow.IpCidr[i].Contains('%') || !CidrHelper.TryParseCanonical(allow.IpCidr[i], out _))
                throw new ProfileValidationException($"{stunPath}.ip_cidr[{i}]", "profile.privacy.stun_allow.ip_cidr: 必须为规范的 IPv4 或 IPv6 CIDR 网络地址。");
            if (!seenCidrs.Add(allow.IpCidr[i]))
                throw new ProfileValidationException($"{stunPath}.ip_cidr[{i}]", "profile.privacy.stun_allow.ip_cidr: 不能包含重复 CIDR。");
        }
        ValidateProcesses(allow.ProcessName, stunPath + ".process_name");

        var ruleSetTags = new HashSet<string>(StringComparer.Ordinal);
        for (int sourceIndex = 0; sourceIndex < data.Route.RuleSets.Length; sourceIndex++)
        {
            var source = data.Route.RuleSets[sourceIndex];
            string sourcePath = $"profile.route.rule_sets[{sourceIndex}]";
            if (source is null || source.Tags.IsDefaultOrEmpty)
                throw new ProfileValidationException(sourcePath + ".tags", "profile.route.rule_sets.tags: 必须为非空数组。");
            for (int tag = 0; tag < source.Tags.Length; tag++)
                ValidateId(source.Tags[tag], ruleSetTags, $"route.rule_sets[{sourceIndex}].tags[{tag}]");
            ValidateRuleSetUrl(source.Url, sourcePath + ".url");
            if (!GoDurationHelper.TryNormalizePositiveExtendedDuration(source.UpdateInterval, out _))
                throw new ProfileValidationException(sourcePath + ".update_interval", "profile.route.rule_sets.update_interval: 必须为有效的正 duration，且不能超出 int64 纳秒范围。");
            if (source.Tags.Length > 1 && !source.Url.Contains("{tag}", StringComparison.Ordinal))
                throw new ProfileValidationException(sourcePath + ".url", "profile.route.rule_sets.url: 多标签来源必须包含 {tag} 占位符。");
        }
        if (validateReferences && !ruleSetTags.IsSupersetOf([RuleSetTags.Ads, RuleSetTags.Cn, RuleSetTags.CnIp]))
            throw new ProfileValidationException("profile.route.rule_sets", "profile.route.rule_sets: 必须保留广告与国内规则集。");

        if (!Enum.IsDefined(data.Dns.ControlResolver))
            throw new ProfileValidationException("profile.dns.control_resolver",
                "profile.dns.control_resolver: 仅允许直连解析器 DomesticPrimary 或 DomesticSecondary。");
        if (data.Dns.Resolvers is null)
            throw new ProfileValidationException("profile.dns.resolvers", "profile.dns.resolvers: 必须为对象。");
        foreach (var (role, resolver) in data.Dns.Resolvers.All())
        {
            string resolverPath = $"profile.dns.resolvers.{role}";
            if (resolver is null)
                throw new ProfileValidationException(resolverPath, $"{resolverPath}: 必须为对象。");
            if (!IPAddress.TryParse(resolver.Server, out var address)
                || address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != resolver.Server
                || address.GetAddressBytes()[0] is 0 or >= 224)
                throw new ProfileValidationException(resolverPath + ".server", "profile.dns.resolvers.server: 必须为规范的单播 IPv4 字面量，不能使用域名、IPv6、0.* 或首段大于等于 224 的地址。");
            if (!DomainNameHelper.IsValid(resolver.ServerName))
                throw new ProfileValidationException(resolverPath + ".server_name", "profile.dns.resolvers.server_name: 必须为有效的 ASCII DNS 名称，不能为 IP、URL 或通配符。");
        }

        var reservedTags = new HashSet<string>(StringComparer.Ordinal)
        {
            SingboxTags.MainProxyGroup,
            SingboxTags.DirectOutbound,
            SingboxTags.TailscaleEndpoint,
            SingboxTags.TailscaleDns,
            SingboxTags.DirectAliDns,
            SingboxTags.DirectAliDnsSecondary,
            SingboxTags.FakeIpDns,
            SingboxTags.LocalDns,
            SingboxTags.ProxyGoogleDns,
            SingboxTags.ProxyCloudflareDns,
            SingboxTags.TunInbound,
            SingboxTags.ApiService,
            HttpClientTags.RuleSetProxy,
            HttpClientTags.DashboardDirect
        };
        reservedTags.UnionWith(DnsResponseTags.BaseTags);
        reservedTags.UnionWith(DnsResponseTags.BaseTags.Select(DnsResponseTags.ForAddressQuery));
        reservedTags.UnionWith(DnsResponseTags.BaseTags.Select(tag => DnsResponseTags.ForAddressQuery(tag, "AAAA")));
        for (int source = 0; source < data.Route.RuleSets.Length; source++)
            for (int tag = 0; tag < data.Route.RuleSets[source].Tags.Length; tag++)
                ReserveTag(data.Route.RuleSets[source].Tags[tag], $"route.rule_sets[{source}].tags[{tag}]");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var regions = ImmutableArray.CreateBuilder<RegionDefinition>();
        for (int index = 0; index < data.Route.Regions.Length; index++)
        {
            var region = data.Route.Regions[index];
            string regionPath = $"route.regions[{index}]";
            if (region is null) throw new ProfileValidationException("profile.route.regions", "profile.route.regions: 元素必须为对象。");
            ValidateId(region.Id, ids, regionPath + ".id");
            ReserveTag(region.DisplayName, regionPath + ".display_name");
            ReserveTag($"{region.DisplayName} AUTO", regionPath + ".display_name");
            if (string.IsNullOrWhiteSpace(region.Pattern))
                throw new ProfileValidationException("profile." + regionPath + ".pattern", "profile.route.regions.pattern: 匹配表达式不能为空。");
            try
            {
                regions.Add(new RegionDefinition(region.Id, region.DisplayName,
                    new Regex(region.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(250))));
            }
            catch (ArgumentException ex)
            {
                throw new ProfileValidationException("profile." + regionPath + ".pattern", "profile.route.regions.pattern: 无效的正则表达式。", ex);
            }
        }

        var serviceIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < data.Route.Services.Length; index++)
        {
            var service = data.Route.Services[index];
            string servicePath = $"route.services[{index}]";
            if (service is null) throw new ProfileValidationException("profile.route.services", "profile.route.services: 元素必须为对象。");
            ValidateId(service.Id, serviceIds, servicePath + ".id");
            ReserveTag(service.Name, servicePath + ".name");
            ValidateUniqueDomains(service.Domain, "profile." + servicePath + ".domain");
            ValidateProcesses(service.ProcessName, "profile." + servicePath + ".process_name");
            if (!service.HasDnsRules && service.ProcessName.IsEmpty)
                throw new ProfileValidationException("profile." + servicePath, "profile.route.services: rule_sets、domain、process_name 至少一项非空。");
            if (!service.Domain.IsEmpty)
                ReserveTag(service.DomainTag, servicePath + ".domain");
            if (validateReferences && service.DefaultRegion is { } id && !ids.Contains(id))
                throw new ProfileValidationException("profile." + servicePath + ".default_region", "profile.route.services.default_region: 引用了不存在的地区。");
            if ((validateReferences && service.RuleSets.Any(tag => !ruleSetTags.Contains(tag)))
                || service.RuleSets.Distinct(StringComparer.Ordinal).Count() != service.RuleSets.Length)
                throw new ProfileValidationException("profile." + servicePath + ".rule_sets", "profile.route.services.rule_sets: 必须为不重复且全部引用已声明 rule-set 的数组。");
            if (validateReferences && service.RuleSets.Contains(RuleSetTags.CnIp))
                throw new ProfileValidationException("profile." + servicePath + ".rule_sets",
                    "profile.route.services.rule_sets: cnip 为 IP 专用规则集，不能用于服务 DNS 查询前分类。");

            if (!service.HasDnsRules) continue;
            ReserveTag(SingboxTags.ServiceDns(service.Id, "cloudflare"), servicePath + ".id");
            ReserveTag(SingboxTags.ServiceDns(service.Id, "google"), servicePath + ".id");
            foreach (string suffix in new[] { "primary", "secondary", "primary-a", "secondary-a", "primary-aaaa", "secondary-aaaa" })
                ReserveTag($"response-service-{service.Id}-{suffix}", servicePath + ".id");
        }
        return (regions.ToImmutable(), reservedTags.ToImmutableHashSet(StringComparer.Ordinal));

        static void ValidateProcesses(ImmutableArray<string> names, string path)
        {
            var seenProcesses = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                if (string.IsNullOrEmpty(name) || name != name.Trim() || name.Any(char.IsControl) || name.IndexOfAny(['/', '\\', '*', '?']) >= 0)
                    throw new ProfileValidationException($"{path}[{i}]", $"{path}: 必须为不含路径和通配符的进程名。");
                if (!seenProcesses.Add(name))
                    throw new ProfileValidationException($"{path}[{i}]", $"{path}: 不能包含重复进程名。");
            }
        }

        void ReserveTag(string tag, string field)
        {
            if (string.IsNullOrWhiteSpace(tag) || tag != tag.Trim() || tag.Any(char.IsControl) || !reservedTags.Add(tag))
                throw new ProfileValidationException($"profile.{field}", $"profile.{field}: 名称不能为空、含控制字符或首尾空白，也不能与其他地区、服务或保留 tag 冲突。");
        }
    }

    private void ValidateSettings()
    {
        if (!Enum.IsDefined(Log.Level))
            throw new ProfileValidationException("profile.log.level", "profile.log.level: 无效的日志级别。");
        if (Features.Api.ListenPort is < 1 or > 65535)
            throw new ProfileValidationException("profile.features.api.listen_port", "profile.features.api.listen_port: 必须为 1–65535 的有效端口。");
        if (string.IsNullOrWhiteSpace(Features.Tailscale.TaildropDirectory) || Features.Tailscale.TaildropDirectory.Any(char.IsControl))
            throw new ProfileValidationException("profile.features.tailscale.taildrop_directory",
                "profile.features.tailscale.taildrop_directory: 不能为空或包含控制字符。");
        if (!data.Route.Regions.Any(region => region.Id == Route.MainDefaultRegion))
            throw new ProfileValidationException("profile.route.main_default_region", "profile.route.main_default_region: 必须引用已声明地区。");
        if (!Enum.IsDefined(Dns.AddressFamily) || !Enum.IsDefined(Dns.SelectionMode) || !Enum.IsDefined(Dns.AddressMode))
            throw new ProfileValidationException("profile.dns", "profile.dns: 无效的地址族、DNS 地址模式或 DNS 选择模式。");
        ValidateUniqueDomains(Dns.LocalDomainSuffixes, "profile.dns.local_domain_suffixes");
        if (Platform != TargetPlatform.Linux && Route.Tun.MultiQueue == true)
            throw new ProfileValidationException("profile.route.tun.multi_queue", "profile.route.tun.multi_queue: 仅支持 Linux。");
        if (Platform == TargetPlatform.Windows && Route.Tun.AutoRedirect == true)
            throw new ProfileValidationException("profile.route.tun.auto_redirect", "profile.route.tun.auto_redirect: 不支持 Windows。");

        Duration(Tuning.ConnectTimeout, "profile.tuning.connect_timeout");
        Duration(Tuning.UrlTestInterval, "profile.tuning.url_test_interval");
        Duration(Tuning.UrlTestIdleTimeout, "profile.tuning.url_test_idle_timeout");
        if (GoDurationHelper.Nanoseconds(Tuning.UrlTestInterval) > GoDurationHelper.Nanoseconds(Tuning.UrlTestIdleTimeout))
            throw new ProfileValidationException("profile.tuning.url_test_interval",
                "profile.tuning.url_test_interval: 不能大于 tuning.url_test_idle_timeout。");
        if (Tuning.TcpKeepAlive is { } keepAlive) Duration(keepAlive, "profile.tuning.tcp_keep_alive");
        if (Tuning.TcpKeepAliveInterval is { } interval) Duration(interval, "profile.tuning.tcp_keep_alive_interval");

        var families = new HashSet<AddressFamily>();
        var tunCidrs = new List<Cidr>();
        foreach (string address in Route.Tun.Addresses)
        {
            if (!CidrHelper.TryParseCanonicalAddressPrefix(address, out Cidr tun) || !families.Add(tun.Family))
                throw new ProfileValidationException("profile.route.tun.addresses", "profile.route.tun.addresses: 必须是规范且不重复地址族的 CIDR 地址。");
            tunCidrs.Add(tun);
        }
        if (!families.SetEquals([AddressFamily.InterNetwork, AddressFamily.InterNetworkV6]))
            throw new ProfileValidationException("profile.route.tun.addresses", "profile.route.tun.addresses: 必须同时提供 IPv4 与 IPv6 捕获地址。");

        ValidateFakeIp(Dns.FakeIp, tunCidrs, Dns.AddressMode);
        Duration(Route.Sniff.Timeout, "profile.route.sniff.timeout");
        Duration(Dns.Timeout, "profile.dns.timeout");
        if (!Uri.TryCreate(Tuning.UrlTestUrl, UriKind.Absolute, out var probe) || probe.Scheme is not ("http" or "https")
            || string.IsNullOrEmpty(probe.Host) || !string.IsNullOrEmpty(probe.UserInfo) || !string.IsNullOrEmpty(probe.Fragment)
            || Tuning.UrlTestUrl.Any(char.IsWhiteSpace) || !probe.IsWellFormedOriginalString())
            throw new ProfileValidationException("profile.tuning.url_test_url", "profile.tuning.url_test_url: 必须是有效的 HTTP(S) URL，不含用户信息或片段。");
        if (Tuning.UrlTestTolerance is < 1 or > ushort.MaxValue)
            throw new ProfileValidationException("profile.tuning.url_test_tolerance", "profile.tuning.url_test_tolerance: tolerance 必须在 1–65535ms 范围内；核心会将 0 解释为默认 50ms，不支持零容差。");
        if (Dns.CacheCapacity == 0)
            throw new ProfileValidationException("profile.dns.cache_capacity", "profile.dns.cache_capacity: 缓存容量必须为正。");
        if (Route.Sniff.ExcludedPorts.Any(port => port is < 1 or > 65535)
            || Route.Sniff.ExcludedPorts.Distinct().Count() != Route.Sniff.ExcludedPorts.Length)
            throw new ProfileValidationException("profile.route.sniff.excluded_ports", "profile.route.sniff.excluded_ports: 排除端口必须有效且唯一。");
    }

    private void ValidateFakeIp(FakeIpProfile fakeIp, List<Cidr> tunCidrs, DnsAddressMode addressMode)
    {
        if (fakeIp is null)
            throw new ProfileValidationException("profile.dns.fakeip", "profile.dns.fakeip: 必须为对象。");
        if (!CidrHelper.TryParseCanonical(fakeIp.Inet4Range, out Cidr inet4) || inet4.Family != AddressFamily.InterNetwork)
            throw new ProfileValidationException("profile.dns.fakeip.inet4_range",
                "profile.dns.fakeip.inet4_range: 必须为规范的 IPv4 CIDR 网络地址。");
        if (!CidrHelper.TryParseCanonical(fakeIp.Inet6Range, out Cidr inet6) || inet6.Family != AddressFamily.InterNetworkV6)
            throw new ProfileValidationException("profile.dns.fakeip.inet6_range",
                "profile.dns.fakeip.inet6_range: 必须为规范的 IPv6 CIDR 网络地址。");
        if (addressMode == DnsAddressMode.FakeIp)
        {
            if (!FakeIpRangePolicy.HasMinimumCapacity(inet4))
                throw new ProfileValidationException("profile.dns.fakeip.inet4_range",
                    "profile.dns.fakeip.inet4_range: 至少需要 1024 个可用地址，前缀长度不能大于 /21。");
            if (!FakeIpRangePolicy.HasMinimumCapacity(inet6))
                throw new ProfileValidationException("profile.dns.fakeip.inet6_range",
                    "profile.dns.fakeip.inet6_range: 至少需要 1024 个可用地址，前缀长度不能大于 /117。");
            if (!FakeIpRangePolicy.IsAllowed(inet4))
                throw new ProfileValidationException("profile.dns.fakeip.inet4_range",
                    "profile.dns.fakeip.inet4_range: 必须位于保留用途的 198.18.0.0/15 内。");
            if (!FakeIpRangePolicy.IsAllowed(inet6))
                throw new ProfileValidationException("profile.dns.fakeip.inet6_range",
                    "profile.dns.fakeip.inet6_range: 必须位于 2001:2::/48 内。");
            foreach (Cidr tun in tunCidrs)
            {
                if (CidrHelper.Overlaps(inet4, tun) || CidrHelper.Overlaps(inet6, tun))
                    throw new ProfileValidationException("profile.dns.fakeip",
                        "profile.dns.fakeip: FakeIP 地址范围不能与 TUN 捕获地址重叠。");
            }
            foreach (var (_, resolver) in Dns.Resolvers.All())
            {
                IPAddress address = IPAddress.Parse(resolver.Server);
                if (inet4.Contains(address) || inet6.Contains(address))
                    throw new ProfileValidationException("profile.dns.fakeip",
                        "profile.dns.fakeip: FakeIP 地址范围不能包含 DNS resolver 地址。");
            }
        }
        ValidateUniqueDomains(fakeIp.RealIpDomains, "profile.dns.fakeip.realip_domains");
        ValidateUniqueDomains(fakeIp.RealIpDomainSuffixes, "profile.dns.fakeip.realip_domain_suffixes");
    }

    private static void ValidateUniqueDomains(ImmutableArray<string> domains, string path, bool wildcard = false)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < domains.Length; index++)
        {
            string value = domains[index];
            if (!DomainNameHelper.IsValid(value, allowWildcard: wildcard))
                throw new ProfileValidationException($"{path}[{index}]",
                    $"{path}: 必须是无前后点的 ASCII 域名；国际域名使用 punycode，只有 domain_wildcard 允许 *。");
            if (!seen.Add(value))
                throw new ProfileValidationException($"{path}[{index}]",
                    $"{path}: 不能包含重复域名。");
        }
    }

    private static void Duration(string value, string path)
    {
        if (!GoDurationHelper.IsPositiveDuration(value))
            throw new ProfileValidationException($"{path}", $"{path}: 必须为有效的正 Go duration，且不能超出 int64 纳秒范围。");
    }

    private static bool IsValidId(string id) =>
        id is { Length: > 0 and <= 32 } && id[0] is >= 'a' and <= 'z'
        && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    private static void ValidateId(string id, HashSet<string> ids, string section)
    {
        if (!IsValidId(id) || !ids.Add(id))
            throw new ProfileValidationException($"profile.{section}", $"profile.{section}: id 必须唯一，且为以小写字母开头的 1–32 位小写字母、数字或连字符。");
    }

    private static void ValidateRuleSetUrl(string url, string path)
    {
        string expanded = url.Replace("{tag}", "boxforge-tag", StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(url) || url.Any(char.IsWhiteSpace) || url.Any(char.IsControl)
            || expanded.Contains('{') || expanded.Contains('}')
            || !Uri.TryCreate(expanded, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString()
            || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host)
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new ProfileValidationException(path, "profile.route.rule_sets.url: 必须为绝对 HTTPS URL，不含空白、用户信息、片段或未知占位符。");
        int authorityEnd = url.IndexOfAny(['/', '?', '#'], url.IndexOf("://", StringComparison.Ordinal) + 3);
        if (url[..(authorityEnd < 0 ? url.Length : authorityEnd)].Contains("{tag}", StringComparison.Ordinal))
            throw new ProfileValidationException(path, "profile.route.rule_sets.url: {tag} 只能位于路径或查询部分。");
    }
}
