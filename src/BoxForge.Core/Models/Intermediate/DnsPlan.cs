using BoxForge.Exceptions;
using System.Collections.Immutable;
using System.Net;
using BoxForge.Configuration;
using BoxForge.Helpers;

namespace BoxForge.Models.Intermediate;

internal sealed record DnsPlan(
    AddressFamilyPolicy AddressFamily,
    DnsResolverSelectionMode SelectionMode,
    IReadOnlyList<DnsHttpsResolverPlan> Resolvers,
    bool TailscaleEnabled,
    string FinalResolver,
    string Timeout,
    uint CacheCapacity,
    DomainBlockPlan Block)
{
    internal DnsAddressMode AddressMode { get; init; } = DnsAddressMode.RealIp;
    internal ImmutableArray<string> LocalDomainSuffixes { get; init; } = [];
    internal FakeIpPlan? FakeIp { get; init; }
    internal required ImmutableArray<DnsResolverPoolPlan> Pools { get; init; }

    internal void Validate()
    {
        var diagnostics = new List<ConfigDiagnostic>();
        CollectDiagnostics(diagnostics);
        ConfigValidationException.ThrowIfAny(diagnostics);
    }

    internal void CollectDiagnostics(List<ConfigDiagnostic> diagnostics)
    {
        if (!Enum.IsDefined(AddressFamily))
            diagnostics.Add(new("IR008", "plan.dns.address_family", "DNS 地址族无效。"));
        if (!Enum.IsDefined(SelectionMode))
            diagnostics.Add(new("IR008", "plan.dns.selection_mode", "DNS 选择模式无效。"));
        if (LocalDomainSuffixes.IsDefault)
            diagnostics.Add(new("IR008", "plan.dns.local_domain_suffixes", "本地 DNS 域名后缀数组必须初始化。"));
        else
            ValidateDomainList(LocalDomainSuffixes, "plan.dns.local_domain_suffixes", diagnostics);
        if (Block is null)
            diagnostics.Add(new("IR008", "plan.dns.block", "DNS 域名阻断计划不能为 null。"));
        else
            Block.CollectDiagnostics("plan.dns.block", diagnostics);
        ValidateFakeIp(diagnostics);
        var resolvers = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < Resolvers.Count; index++)
        {
            DnsHttpsResolverPlan resolver = Resolvers[index];
            string path = $"plan.dns.resolvers[{index}]";
            if (string.IsNullOrWhiteSpace(resolver.Name) || !resolvers.Add(resolver.Name))
                diagnostics.Add(new("IR009", path + ".name", "DNS 解析器名称必须非空且唯一。"));
            if (string.IsNullOrWhiteSpace(resolver.Address))
                diagnostics.Add(new("IR008", path + ".address", "DNS 解析器地址不能为空。"));
            if (string.IsNullOrWhiteSpace(resolver.ServerName))
                diagnostics.Add(new("IR008", path + ".server_name", "DNS 解析器 TLS 名称不能为空。"));
        }
        if (!resolvers.Contains(FinalResolver))
            diagnostics.Add(new("IR006", "plan.dns.final_resolver", "DNS 最终解析器必须已声明。"));
        if (Pools.IsDefaultOrEmpty)
        {
            diagnostics.Add(new("IR008", "plan.dns.pools", "DNS 计划必须包含解析池。"));
            return;
        }
        var services = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < Pools.Length; index++)
        {
            string path = $"plan.dns.pools[{index}]";
            if (Pools[index] is not { } pool)
            {
                diagnostics.Add(new("IR008", path, "DNS 解析池不能为 null。"));
                continue;
            }
            if (!Enum.IsDefined(pool.Kind))
                diagnostics.Add(new("IR008", path + ".kind", "DNS 解析池类型无效。"));
            if ((pool.Kind == DnsPoolKind.Global) != (index == Pools.Length - 1))
                diagnostics.Add(new("IR011", path, "DNS 全局解析池必须唯一且位于最后。"));
            if (pool.Kind == DnsPoolKind.Service)
            {
                if (string.IsNullOrWhiteSpace(pool.ServiceId) || !services.Add(pool.ServiceId))
                    diagnostics.Add(new("IR009", path + ".service_id", "DNS 服务标识必须非空且唯一。"));
                if (pool.RuleSets.IsDefaultOrEmpty)
                    diagnostics.Add(new("IR011", path, "DNS 服务解析池必须限定规则集。"));
            }
            else if (pool.ServiceId is not null
                || (pool.Kind == DnsPoolKind.Global ? !pool.RuleSets.IsDefault
                    : pool.RuleSets.IsDefault || !pool.RuleSets.SequenceEqual([RuleSetTags.Cn])))
                diagnostics.Add(new("IR011", path, "国内和全局解析池的范围或服务绑定无效。"));
            if (!resolvers.Contains(pool.PrimaryServer))
                diagnostics.Add(new("IR006", path + ".primary_server", "DNS 解析池引用了未声明的主解析器。"));
            if (!resolvers.Contains(pool.SecondaryServer))
                diagnostics.Add(new("IR006", path + ".secondary_server", "DNS 解析池引用了未声明的备解析器。"));
            if (pool.PrimaryServer == pool.SecondaryServer)
                diagnostics.Add(new("IR011", path, "DNS 解析池主备解析器必须不同。"));
        }
        if (Pools.Count(pool => pool?.Kind == DnsPoolKind.Domestic) != 1)
            diagnostics.Add(new("IR011", "plan.dns.pools", "DNS 必须包含唯一的国内解析池。"));
    }

    private void ValidateFakeIp(List<ConfigDiagnostic> diagnostics)
    {
        if (!Enum.IsDefined(AddressMode))
        {
            diagnostics.Add(new("IR008", "plan.dns.address_mode", "DNS 地址模式无效。"));
            return;
        }
        if (AddressMode != DnsAddressMode.FakeIp)
        {
            if (FakeIp is not null)
                diagnostics.Add(new("IR008", "plan.dns.fakeip", "RealIp 模式不能包含 FakeIP 计划。"));
            return;
        }
        if (FakeIp is not { } fakeIp)
        {
            diagnostics.Add(new("IR008", "plan.dns.fakeip", "FakeIp 模式必须包含 FakeIP 计划。"));
            return;
        }
        if (!CidrHelper.TryParseCanonical(fakeIp.Inet4Range, out Cidr inet4)
            || inet4.Family != System.Net.Sockets.AddressFamily.InterNetwork)
            diagnostics.Add(new("IR008", "plan.dns.fakeip.inet4_range", "FakeIP IPv4 范围无效。"));
        else if (!FakeIpRangePolicy.HasMinimumCapacity(inet4) || !FakeIpRangePolicy.IsAllowed(inet4))
            diagnostics.Add(new("IR008", "plan.dns.fakeip.inet4_range",
                "FakeIP IPv4 范围必须位于 198.18.0.0/15 且至少包含 1024 个可用地址。"));
        if (fakeIp.Inet6Range is { } inet6Range)
        {
            if (!CidrHelper.TryParseCanonical(inet6Range, out Cidr inet6)
                || inet6.Family != System.Net.Sockets.AddressFamily.InterNetworkV6)
                diagnostics.Add(new("IR008", "plan.dns.fakeip.inet6_range", "FakeIP IPv6 范围无效。"));
            else if (!FakeIpRangePolicy.HasMinimumCapacity(inet6) || !FakeIpRangePolicy.IsAllowed(inet6))
                diagnostics.Add(new("IR008", "plan.dns.fakeip.inet6_range",
                    "FakeIP IPv6 范围必须位于 2001:2::/48 且至少包含 1024 个可用地址。"));
        }
        else if (AddressFamily == AddressFamilyPolicy.DualStack)
            diagnostics.Add(new("IR008", "plan.dns.fakeip.inet6_range", "DualStack 的 FakeIP 必须提供 IPv6 范围。"));
        foreach (string? value in new[] { fakeIp.Inet4Range, fakeIp.Inet6Range })
            if (CidrHelper.TryParseCanonical(value, out Cidr range))
                for (int index = 0; index < Resolvers.Count; index++)
                    if (IPAddress.TryParse(Resolvers[index].Address, out var address) && range.Contains(address))
                        diagnostics.Add(new("IR008", $"plan.dns.resolvers[{index}].address",
                            "DNS resolver 地址不能位于 FakeIP 范围内。"));
        ValidateDomainList(fakeIp.RealIpDomains, "plan.dns.fakeip.realip_domains", diagnostics);
        ValidateDomainList(fakeIp.RealIpDomainSuffixes, "plan.dns.fakeip.realip_domain_suffixes", diagnostics);
    }

    internal static void ValidateDomainList(ImmutableArray<string> domains, string path,
        List<ConfigDiagnostic> diagnostics, bool allowWildcard = false)
    {
        if (domains.IsDefault)
        {
            diagnostics.Add(new("IR008", path, "域名列表必须初始化。"));
            return;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < domains.Length; index++)
        {
            string value = domains[index];
            if (!DomainNameHelper.IsValid(value, allowWildcard))
                diagnostics.Add(new("IR008", $"{path}[{index}]", "必须为有效的 ASCII 域名。"));
            else if (!seen.Add(value))
                diagnostics.Add(new("IR011", $"{path}[{index}]", "域名列表不能包含重复项。"));
        }
    }
}

internal sealed record DomainBlockPlan(
    ImmutableArray<string> Domain,
    ImmutableArray<string> DomainSuffix,
    ImmutableArray<string> DomainWildcard)
{
    internal static readonly DomainBlockPlan Empty = new([], [], []);

    internal bool IsEmpty => Domain.IsDefaultOrEmpty && DomainSuffix.IsDefaultOrEmpty && DomainWildcard.IsDefaultOrEmpty;

    internal static DomainBlockPlan FromProfile(DomainBlockProfile profile) => new(
        [.. profile.Domain.Select(domain => domain.ToLowerInvariant())],
        [.. profile.DomainSuffix.Select(domain => domain.ToLowerInvariant())],
        profile.DomainWildcard);

    internal void CollectDiagnostics(string path, List<ConfigDiagnostic> diagnostics)
    {
        DnsPlan.ValidateDomainList(Domain, path + ".domain", diagnostics);
        DnsPlan.ValidateDomainList(DomainSuffix, path + ".domain_suffix", diagnostics);
        DnsPlan.ValidateDomainList(DomainWildcard, path + ".domain_wildcard", diagnostics, allowWildcard: true);
    }
}

internal sealed record FakeIpPlan(
    string Inet4Range,
    string? Inet6Range,
    ImmutableArray<string> RealIpDomains,
    ImmutableArray<string> RealIpDomainSuffixes);

internal sealed record DnsHttpsResolverPlan(string Name, string Address, string ServerName, string? Detour);

internal sealed record DnsResolverPoolPlan(
    DnsPoolKind Kind,
    ImmutableArray<string> RuleSets,
    string PrimaryServer,
    string SecondaryServer,
    string? ServiceId = null);

internal enum DnsPoolKind { Service, Domestic, Global }
