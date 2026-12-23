using BoxForge.Configuration;
using System.Collections.Immutable;
using BoxForge.Exceptions;
using BoxForge.Helpers;

namespace BoxForge.Models.Intermediate;

internal sealed record ConfigurationPlan(
    TargetPlatform Platform,
    AddressFamilyPolicy AddressFamily,
    DnsResolverSelectionMode SelectionMode,
    string ProbeInterval,
    TunPlan Tun,
    IReadOnlyList<ProxyNode> Nodes,
    ProfileGroupPlan Groups,
    DnsPlan Dns,
    RoutePlan Route,
    bool TailscaleEndpointEnabled,
    string TaildropDirectory,
    bool ApiServiceEnabled,
    IReadOnlyList<HttpClientPlan> HttpClients)
{
    internal SingboxLogLevel LogLevel { get; init; } = SingboxLogLevel.Warn;
    internal bool TailscaleAcceptRoutes { get; init; } = true;
    internal bool TailscaleOnDemand { get; init; } = true;
    internal int ApiListenPort { get; init; } = 9090;
    internal required ImmutableDictionary<string, DomainResolverPlan> NodeResolvers { get; init; }
    internal required DomainResolverPlan DirectResolver { get; init; }

    internal void Validate()
    {
        var diagnostics = new List<ConfigDiagnostic>();
        Groups.CollectDiagnostics(diagnostics);
        Dns.CollectDiagnostics(diagnostics);
        Route.CollectDiagnostics(diagnostics);
        if (!Enum.IsDefined(LogLevel))
            diagnostics.Add(new("IR008", "plan.log.level", "日志级别无效。"));
        if (ApiServiceEnabled && ApiListenPort is < 1 or > 65535)
            diagnostics.Add(new("IR008", "plan.services.api.listen_port", "API 监听端口必须为 1–65535。"));
        if (TailscaleEndpointEnabled && (string.IsNullOrWhiteSpace(TaildropDirectory) || TaildropDirectory.Any(char.IsControl)))
            diagnostics.Add(new("IR008", "plan.endpoints.tailscale.taildrop_directory", "Taildrop 目录无效。"));
        if (Dns.AddressMode == DnsAddressMode.FakeIp && Dns.FakeIp is { } fakeIp && !Tun.Addresses.IsDefault)
            foreach (string? value in new[] { fakeIp.Inet4Range, fakeIp.Inet6Range })
                if (CidrHelper.TryParseCanonical(value, out Cidr range))
                    for (int index = 0; index < Tun.Addresses.Length; index++)
                        if (CidrHelper.TryParseAddressPrefix(Tun.Addresses[index], out Cidr tun)
                            && CidrHelper.Overlaps(range, tun))
                            diagnostics.Add(new("IR008", $"plan.tun.addresses[{index}]",
                                "TUN 地址不能与 FakeIP 范围重叠。"));
        if (Dns.AddressFamily != AddressFamily)
            diagnostics.Add(new("IR001", "plan.dns.address_family", "DNS 地址族必须与平台策略一致。"));
        if (Route.AddressFamily != AddressFamily)
            diagnostics.Add(new("IR001", "plan.route.address_family", "路由地址族必须与平台策略一致。"));
        if (Dns.SelectionMode != SelectionMode)
            diagnostics.Add(new("IR001", "plan.dns.selection_mode", "DNS 选择模式必须与平台策略一致。"));
        if (Platform == TargetPlatform.Windows && Tun.AutoRedirect == true)
            diagnostics.Add(new("IR008", "plan.tun.auto_redirect", "auto_redirect 不支持 Windows。"));
        if (Platform != TargetPlatform.Linux && Tun.MultiQueue == true)
            diagnostics.Add(new("IR008", "plan.tun.multi_queue", "multi_queue 仅支持 Linux。"));
        if (Tun.Addresses.IsDefaultOrEmpty)
            diagnostics.Add(new("IR008", "plan.tun.addresses", "TUN 地址不能为空或未初始化。"));
        for (int index = 0; index < Groups.Probes.Count; index++)
        {
            if (Groups.Probes[index].Interval != ProbeInterval)
                diagnostics.Add(new("IR001", $"plan.groups.probes[{index}].interval", "探测间隔必须与平台策略一致。"));
        }

        var nodesByName = Nodes.ToLookup(node => node.Name, StringComparer.Ordinal);
        var leaves = nodesByName.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        for (int index = 0; index < Groups.Leaves.Count; index++)
            Require(leaves, Groups.Leaves[index], "IR002", $"plan.groups.leaves[{index}]");
        var targets = new HashSet<string>(leaves, StringComparer.Ordinal) { Groups.Main.Name, Groups.DirectName };
        targets.UnionWith(Groups.Regions.Select(group => group.Name));
        targets.UnionWith(Groups.Probes.Select(group => group.Name));
        targets.UnionWith(Groups.Services.Select(group => group.Name));
        if (TailscaleEndpointEnabled)
            targets.Add(SingboxTags.TailscaleEndpoint);
        if (Dns.TailscaleEnabled && !TailscaleEndpointEnabled)
            diagnostics.Add(new("IR004", "plan.dns.tailscale_enabled", "Tailscale DNS 需要已声明的 endpoint。"));
        if (Route.TailscaleEnabled && !TailscaleEndpointEnabled)
            diagnostics.Add(new("IR004", "plan.route.tailscale_enabled", "Tailscale 路由需要已声明的 endpoint。"));
        Require(targets, Route.FinalOutbound, "IR003", "plan.route.final_outbound");
        if (Route.Stun?.ProxyOutbound is { } stunProxy)
            Require(targets, stunProxy, "IR003", "plan.route.stun.proxy_outbound");
        Require(targets, SingboxTags.DirectOutbound, "IR003", "plan.route.direct");
        for (int index = 0; !Route.Services.IsDefault && index < Route.Services.Length; index++)
            if (Route.Services[index] is { } service)
                Require(targets, service.Outbound, "IR003", $"plan.route.services[{index}].outbound");
        for (int index = 0; index < Dns.Resolvers.Count; index++)
        {
            if (Dns.Resolvers[index].Detour is { } detour)
                Require(targets, detour, "IR003", $"plan.dns.resolvers[{index}].detour");
        }

        var ruleSets = Route.RuleSets.Where(source => !source.Tags.IsDefault).SelectMany(source => source.Tags).ToHashSet(StringComparer.Ordinal);
        Require(ruleSets, RuleSetTags.Ads, "IR005", "plan.dns.blocked_rule_set");
        if (!Dns.Pools.IsDefaultOrEmpty)
        {
            var serviceRoutes = Route.Services.IsDefault ? [] :
                Route.Services.Where(service => service is not null && !service.RuleSets.IsDefaultOrEmpty).ToArray();
            int domesticIndex = serviceRoutes.Count(service => service.PrecedesDomesticRoutes);
            if (Dns.Pools.Length != serviceRoutes.Length + 2)
                diagnostics.Add(new("IR011", "plan.dns.pools", "DNS 必须依次包含优先服务、国内、普通服务和全局解析池。"));
            for (int index = 0; index < Dns.Pools.Length; index++)
            {
                if (Dns.Pools[index] is not { } pool) continue;
                string path = $"plan.dns.pools[{index}]";
                if (!pool.RuleSets.IsDefault)
                    for (int scope = 0; scope < pool.RuleSets.Length; scope++)
                        Require(ruleSets, pool.RuleSets[scope], "IR005", $"{path}.rule_sets[{scope}]");
                if (index >= serviceRoutes.Length + 2) continue;
                bool domestic = index == domesticIndex;
                bool service = !domestic && index < serviceRoutes.Length + 1;
                int serviceIndex = index < domesticIndex ? index : index - 1;
                string? serviceId = service ? serviceRoutes[serviceIndex].ServiceId : null;
                ImmutableArray<string> scopeSets = service ? serviceRoutes[serviceIndex].RuleSets : domestic ? [RuleSetTags.Cn] : default;
                string? detour = service ? serviceRoutes[serviceIndex].Outbound : domestic ? null : Groups.Main.Name;
                string primary = service ? SingboxTags.ServiceDns(serviceId ?? string.Empty, "cloudflare")
                    : domestic ? SingboxTags.DirectAliDns : SingboxTags.ProxyCloudflareDns;
                string secondary = service ? SingboxTags.ServiceDns(serviceId ?? string.Empty, "google")
                    : domestic ? SingboxTags.DirectAliDnsSecondary : SingboxTags.ProxyGoogleDns;
                bool valid = pool.Kind == (service ? DnsPoolKind.Service : domestic ? DnsPoolKind.Domestic : DnsPoolKind.Global)
                    && pool.ServiceId == serviceId
                    && pool.RuleSets.IsDefault == scopeSets.IsDefault
                    && (scopeSets.IsDefault || pool.RuleSets.SequenceEqual(scopeSets))
                    && pool.PrimaryServer == primary && pool.SecondaryServer == secondary
                    && Dns.Resolvers.Count(resolver => resolver.Name == primary && resolver.Detour == detour) == 1
                    && Dns.Resolvers.Count(resolver => resolver.Name == secondary && resolver.Detour == detour) == 1;
                if (!valid)
                    diagnostics.Add(new("IR011", path, "DNS 解析池的服务绑定、顺序、匹配范围和主备出口必须与路由一致。"));
            }
        }
        var resolvers = Dns.Resolvers.Select(resolver => resolver.Name).ToHashSet(StringComparer.Ordinal);
        string control = Route.DefaultDomainResolver.Server;
        ValidateResolver(DirectResolver, "plan.direct_resolver");
        Require(resolvers, DirectResolver.Server, "IR006", "plan.direct_resolver.server");
        if (DirectResolver != new DomainResolverPlan(control, AddressFamily, true, true))
            diagnostics.Add(new("IR011", "plan.direct_resolver", "直连解析器必须保留平台地址族限制并优先 IPv4。"));
        ValidateResolver(Route.DefaultDomainResolver, "plan.route.default_domain_resolver");
        Require(resolvers, Route.DefaultDomainResolver.Server, "IR006", "plan.route.default_domain_resolver");
        int resolverIndex = 0;
        foreach (var (node, resolver) in NodeResolvers.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            string path = $"plan.node_resolvers[{resolverIndex++}]";
            Require(leaves, node, "IR002", path);
            Require(resolvers, resolver.Server, "IR006", path + ".server");
            ValidateResolver(resolver, path);
            var matchingNodes = nodesByName[node];
            // Duplicate names retain the target validator's SB009 diagnostic.
            if (matchingNodes.Count() == 1 && (AddressFamily == AddressFamilyPolicy.Ipv4Only
                || matchingNodes.First().AddressFamily != AddressFamilyPolicy.Ipv4Only))
                diagnostics.Add(new("IR011", path, "独立节点解析器仅用于双栈控制面下来源声明 IPv4 限制的节点。"));
        }
        for (int index = 0; index < Nodes.Count; index++)
        {
            ProxyNode node = Nodes[index];
            if (AddressFamily == AddressFamilyPolicy.DualStack && node.AddressFamily == AddressFamilyPolicy.Ipv4Only
                && (!NodeResolvers.TryGetValue(node.Name, out var binding)
                    || binding != new DomainResolverPlan(control, AddressFamilyPolicy.Ipv4Only, true)))
                diagnostics.Add(new("IR011", $"plan.nodes[{index}].domain_resolver", "来源 IPv4 限制必须绑定独立的 IPv4 解析器。"));
        }
        if (control is not (SingboxTags.DirectAliDns or SingboxTags.DirectAliDnsSecondary)
            || Route.DefaultDomainResolver != new DomainResolverPlan(control, AddressFamily, true))
            diagnostics.Add(new("IR011", "plan.route.default_domain_resolver", "默认解析器绑定必须符合平台地址族和控制面策略。"));
        for (int index = 0; index < HttpClients.Count; index++)
        {
            HttpClientPlan client = HttpClients[index];
            if (client.Detour is { } detour)
                Require(targets, detour, "IR003", $"plan.http_clients[{index}].detour");
            ValidateResolver(client.Resolver, $"plan.http_clients[{index}].resolver");
            Require(resolvers, client.Resolver.Server, "IR006", $"plan.http_clients[{index}].resolver");
            if (client.Resolver != new DomainResolverPlan(control, AddressFamily, true))
                diagnostics.Add(new("IR011", $"plan.http_clients[{index}].resolver", "HTTP 解析器必须符合客户端角色的地址族策略并禁用 optimistic 过期缓存。"));
        }
        var clients = HttpClients.Select(client => client.Name).ToHashSet(StringComparer.Ordinal);
        Require(clients, Route.DefaultHttpClient, "IR007", "plan.route.default_http_client");
        if (ApiServiceEnabled)
            Require(clients, HttpClientTags.DashboardDirect, "IR007", "plan.services.dashboard.http_client");
        ConfigValidationException.ThrowIfAny(diagnostics);

        void ValidateResolver(DomainResolverPlan resolver, string path)
        {
            if (!Enum.IsDefined(resolver.AddressFamily))
                diagnostics.Add(new("IR008", path + ".address_family", "解析器地址族无效。"));
        }

        void Require(HashSet<string> declarations, string reference, string code, string path)
        {
            if (!declarations.Contains(reference))
                diagnostics.Add(new(code, path, "引用了未声明的目标。"));
        }
    }
}

internal sealed record HttpClientPlan(string Name, string? Detour, DomainResolverPlan Resolver);

internal sealed record DomainResolverPlan(string Server, AddressFamilyPolicy AddressFamily, bool DisableOptimisticCache, bool PreferIpv4 = false);

internal sealed record TunPlan(ImmutableArray<string> Addresses, bool? AutoRedirect, bool? MultiQueue, bool? StrictRoute);
