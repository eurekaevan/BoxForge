using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BoxForge.Configuration;

public enum SingboxLogLevel
{
    Trace,
    Debug,
    Info,
    Warn,
    Error,
    Fatal,
    Panic
}

public enum DnsControlResolver
{
    DomesticPrimary,
    DomesticSecondary
}

public enum StunAllowOutbound
{
    Proxy,
    Direct,
    Route
}

public sealed record LogProfile(SingboxLogLevel Level);

public sealed record FeaturesProfile(TailscaleFeature Tailscale, ApiFeature Api);

public sealed record TailscaleFeature(
    bool Enabled,
    string TaildropDirectory,
    bool AcceptRoutes,
    bool OnDemand);

public sealed record ApiFeature(bool Enabled, int ListenPort);

public sealed record PrivacyProfile(bool BlockStun, StunAllowProfile StunAllow);

public sealed record StunAllowProfile(
    StunAllowOutbound Outbound,
    ImmutableArray<string> Domain,
    ImmutableArray<string> DomainSuffix,
    ImmutableArray<string> IpCidr,
    ImmutableArray<string> ProcessName);

public sealed record DnsProfile(
    AddressFamilyPolicy AddressFamily,
    DnsAddressMode AddressMode,
    ImmutableArray<string> LocalDomainSuffixes,
    [property: JsonPropertyName("fakeip")] FakeIpProfile FakeIp,
    DnsResolverSelectionMode SelectionMode,
    string Timeout,
    uint CacheCapacity,
    DnsControlResolver ControlResolver,
    DnsResolversProfile Resolvers);

public sealed record DnsResolversProfile(
    DnsResolverEndpoint DomesticPrimary,
    DnsResolverEndpoint DomesticSecondary,
    DnsResolverEndpoint ProxyPrimary,
    DnsResolverEndpoint ProxySecondary)
{
    internal IEnumerable<(string Key, DnsResolverEndpoint Endpoint)> All() =>
    [
        ("domestic_primary", DomesticPrimary),
        ("domestic_secondary", DomesticSecondary),
        ("proxy_primary", ProxyPrimary),
        ("proxy_secondary", ProxySecondary)
    ];
}

public sealed record DnsResolverEndpoint(string Server, string ServerName);

public sealed record FakeIpProfile(
    string Inet4Range,
    string Inet6Range,
    [property: JsonPropertyName("realip_domains")] ImmutableArray<string> RealIpDomains,
    [property: JsonPropertyName("realip_domain_suffixes")] ImmutableArray<string> RealIpDomainSuffixes);

public sealed record RouteProfile(
    ImmutableArray<RouteRegionProfile> Regions,
    ImmutableArray<ServiceDefinition> Services,
    ImmutableArray<RouteRuleSetProfile> RuleSets,
    string MainDefaultRegion,
    SniffProfile Sniff,
    DomainBlockProfile Block,
    TunProfile Tun);

public sealed record SniffProfile(
    string Timeout,
    ImmutableArray<int> ExcludedPorts);

public sealed record TunProfile(
    ImmutableArray<string> Addresses,
    bool? StrictRoute,
    bool? AutoRedirect,
    bool? MultiQueue);

public sealed record DomainBlockProfile(
    ImmutableArray<string> Domain,
    ImmutableArray<string> DomainSuffix,
    ImmutableArray<string> DomainWildcard);

public sealed record TuningProfile(
    string ConnectTimeout,
    string? TcpKeepAlive,
    string? TcpKeepAliveInterval,
    string UrlTestInterval,
    string UrlTestUrl,
    int UrlTestTolerance,
    string UrlTestIdleTimeout);

public sealed record RouteRegionProfile(string Id, string DisplayName, string Pattern);

public sealed record RouteRuleSetProfile(ImmutableArray<string> Tags, string Url, string UpdateInterval);

public sealed record ServiceDefinition(
    string Id,
    string Name,
    string? DefaultRegion,
    ImmutableArray<string> RuleSets = default,
    bool PrecedesDomesticRoutes = true)
{
    public ImmutableArray<string> RuleSets { get; init; } = RuleSets.IsDefault ? [] : RuleSets;
    public ImmutableArray<string> Domain { get; init; } = [];
    public ImmutableArray<string> ProcessName { get; init; } = [];
    internal bool HasDnsRules => !RuleSets.IsEmpty || !Domain.IsEmpty;
    internal string DomainTag => $"service-{Id}-domains";
    internal ImmutableArray<string> MatchRuleSets => Domain.IsEmpty ? RuleSets : RuleSets.Add(DomainTag);
}

public sealed record RegionDefinition(
    string Id,
    string DisplayName,
    Regex Pattern);
