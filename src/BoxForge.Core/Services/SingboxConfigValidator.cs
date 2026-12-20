using System.Net;
using System.Net.Sockets;
using BoxForge.Exceptions;
using BoxForge.Models;
using BoxForge.Models.Singbox;
using BoxForge.Configuration;
using BoxForge.Helpers;

namespace BoxForge.Services;

internal interface ISingboxConfigValidator
{
    void Validate(SingboxConfig config, AddressFamilyPolicy addressFamily,
        DnsAddressMode addressMode = DnsAddressMode.RealIp);
}

/// <summary>
/// Validates BoxForge generation constraints and reference integrity.
/// Target syntax and core defaults belong to the automated official <c>sing-box check</c>.
/// Source-field validation remains in the parser and converters.
/// </summary>
internal sealed class SingboxConfigValidator : ISingboxConfigValidator
{
    public void Validate(SingboxConfig config, AddressFamilyPolicy addressFamily,
        DnsAddressMode addressMode = DnsAddressMode.RealIp)
    {
        _ = addressFamily.ToDnsStrategy(); // Reject unknown policies, never silently use DualStack.
        ValidationContext context = CreateValidationContext(config, addressFamily, addressMode);
        ValidateTopLevelReferences(config.Route, context);
        ValidateHttpClients(config, context);
        ValidateServices(config.Services ?? [], context);
        ValidateOutbounds(config.Outbounds, context);
        ValidateDnsServers(config.Dns.Servers, context);
        ValidateDnsRules(config.Dns, context);
        ValidateDnsAddressMode(config, context);
        ValidateRuleSetHttpClients(config.Route.RuleSet, context);
        ValidateCacheFile(config.Experimental?.CacheFile, context.Diagnostics);
        ValidateRouteRules(config.Route.Rules, context);
        ValidateDnsAddressFamilyGuard(config, context);
        if (context.Diagnostics.Count > 0)
            throw new ConfigValidationException(context.Diagnostics);
    }

    private static ValidationContext CreateValidationContext(SingboxConfig config, AddressFamilyPolicy addressFamily,
        DnsAddressMode addressMode)
    {
        var diagnostics = new List<ConfigDiagnostic>();

        var outboundTags = CollectUniqueRequiredTags(
            config.Outbounds.Select(outbound => outbound.Tag),
            "outbounds",
            diagnostics);

        var endpointTags = CollectUniqueRequiredTags(
            config.Endpoints?.Select(endpoint => endpoint.Tag) ?? [],
            "endpoints",
            diagnostics);
        ValidateEndpointTagCollisions(
            config.Endpoints?.Select(endpoint => endpoint.Tag) ?? [],
            outboundTags,
            diagnostics);

        var routeTargets = new HashSet<string>(
            outboundTags,
            StringComparer.Ordinal);
        routeTargets.UnionWith(endpointTags);
        var proxyOutboundTags = new HashSet<string>(
            config.Outbounds.OfType<ProxyOutbound>().Select(outbound => outbound.Tag),
            StringComparer.Ordinal);

        var dnsTags = CollectUniqueRequiredTags(
            config.Dns.Servers.Select(server => server.Tag),
            "dns.servers",
            diagnostics);
        var httpClientTags = CollectUniqueRequiredTags(
            config.HttpClients.Select(client => client.Tag),
            "http_clients",
            diagnostics);
        var ruleSetTags = CollectRuleSetTags(
            config.Route.RuleSet,
            diagnostics);
        var inboundTags = CollectUniqueRequiredTags(
            config.Inbounds.Select(inbound => inbound.Tag),
            "inbounds",
            diagnostics);
        CollectUniqueRequiredTags(
            config.Services?.Select(service => service.Tag) ?? [],
            "services",
            diagnostics);

        return new ValidationContext(
            diagnostics,
            routeTargets,
            proxyOutboundTags,
            endpointTags,
            dnsTags,
            httpClientTags,
            ruleSetTags,
            inboundTags,
            config.Inbounds.Any(inbound => inbound.Type == "tun" && inbound.AutoRedirect == true),
            addressFamily,
            addressMode);
    }

    private static void ValidateTopLevelReferences(
        RouteConfig route,
        ValidationContext context)
    {
        ValidateReference(
            route.Final,
            context.RouteTargets,
            "SB001",
            "route.final",
            "不存在对应的 outbound 或 endpoint。",
            context.Diagnostics);
        ValidateReference(
            route.DefaultHttpClient,
            context.HttpClientTags,
            "SB014",
            "route.default_http_client",
            "引用了不存在的 HTTP client。",
            context.Diagnostics);
        ValidateReference(
            route.DefaultDomainResolver?.Server,
            context.DnsTags,
            "SB004",
            "route.default_domain_resolver.server",
            "引用了不存在的 DNS server。",
            context.Diagnostics);
        if (context.AddressFamily == AddressFamilyPolicy.Ipv4Only
            && route.DefaultDomainResolver?.Strategy != DnsStrategy.Ipv4Only)
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB061",
                "route.default_domain_resolver.strategy",
                "代理节点域名必须使用 ipv4_only 解析策略。"));
        }
        if (route.DefaultDomainResolver?.DisableOptimisticCache != true)
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB064",
                "route.default_domain_resolver.disable_optimistic_cache",
                "代理节点域名解析必须禁用 optimistic 过期缓存。"));
        }
    }

    private static void ValidateHttpClients(
        SingboxConfig config,
        ValidationContext context)
    {
        List<HttpClientConfig> clients = config.HttpClients;
        for (var index = 0; index < clients.Count; index++)
        {
            ValidateReference(
                clients[index].Detour,
                context.RouteTargets,
                "SB015",
                $"http_clients[{index}].detour",
                "引用了不存在的 outbound 或 endpoint。",
                context.Diagnostics);
            ValidateReference(
                clients[index].DomainResolver?.Server,
                context.DnsTags,
                "SB060",
                $"http_clients[{index}].domain_resolver.server",
                "引用了不存在的 DNS server。",
                context.Diagnostics);
            if (clients[index].DomainResolver is { } resolver)
            {
                if (context.AddressFamily == AddressFamilyPolicy.Ipv4Only && resolver.Strategy != DnsStrategy.Ipv4Only)
                    context.Diagnostics.Add(new("SB061", $"http_clients[{index}].domain_resolver.strategy", "HTTP 域名必须使用 ipv4_only 解析策略。"));
                if (resolver.DisableOptimisticCache != true)
                    context.Diagnostics.Add(new("SB064", $"http_clients[{index}].domain_resolver.disable_optimistic_cache", "HTTP 域名解析必须禁用 optimistic 过期缓存。"));
            }
        }
    }

    private static void ValidateServices(
        List<SingboxService> services,
        ValidationContext context)
    {
        for (var index = 0; index < services.Count; index++)
        {
            if (services[index] is not ApiService api)
            {
                continue;
            }

            string path = $"services[{index}]";
            if (api.Listen != "127.0.0.1")
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB066",
                    $"{path}.listen",
                    "sing-box API 必须仅监听 127.0.0.1。"));
            }
            if (api.ListenPort is < 1 or > 65535)
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB067",
                    $"{path}.listen_port",
                    "sing-box API 监听端口必须为 1–65535。"));
            }
            string[] expectedOrigins =
            [
                $"http://127.0.0.1:{api.ListenPort}",
                $"http://localhost:{api.ListenPort}"
            ];
            if (!api.AccessControlAllowOrigin.SequenceEqual(
                    expectedOrigins,
                    StringComparer.Ordinal))
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB068",
                    $"{path}.access_control_allow_origin",
                    "sing-box API 只允许固定的本机 Dashboard origin。"));
            }
            if (api.AccessControlAllowPrivateNetwork)
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB069",
                    $"{path}.access_control_allow_private_network",
                    "sing-box API 不得允许浏览器私网跨域访问。"));
            }
            if (api.Dashboard == null
                || !api.Dashboard.Enabled
                || string.IsNullOrWhiteSpace(api.Dashboard.Path))
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB070",
                    $"{path}.dashboard",
                    "sing-box API Dashboard 必须启用并设置存储路径。"));
            }
            if (api.Dashboard != null)
            {
                ValidateReference(
                    api.Dashboard.HttpClient,
                    context.HttpClientTags,
                    "SB071",
                    $"{path}.dashboard.http_client",
                    "引用了不存在的 HTTP client。",
                    context.Diagnostics);
            }
        }
    }

    private static void ValidateOutbounds(
        List<Outbound> outbounds,
        ValidationContext context)
    {
        for (var index = 0; index < outbounds.Count; index++)
        {
            switch (outbounds[index])
            {
                case DirectOutbound { DomainResolver: { } resolver }:
                    ValidateReference(resolver.Server, context.DnsTags, "SB004",
                        $"outbounds[{index}].domain_resolver.server", "引用了不存在的 DNS server。", context.Diagnostics);
                    if (context.AddressFamily == AddressFamilyPolicy.Ipv4Only && resolver.Strategy != DnsStrategy.Ipv4Only)
                        context.Diagnostics.Add(new("SB061", $"outbounds[{index}].domain_resolver.strategy", "直连域名必须使用 ipv4_only 解析策略。"));
                    if (resolver.DisableOptimisticCache != true)
                        context.Diagnostics.Add(new("SB064", $"outbounds[{index}].domain_resolver.disable_optimistic_cache", "直连域名解析必须禁用 optimistic 过期缓存。"));
                    break;
                case SelectorOutbound selector:
                    ValidateSelectorOutbound(selector, index, context);
                    break;
                case UrlTestOutbound urlTest:
                    ValidateUrlTestOutbound(urlTest, index, context);
                    break;
                case ProxyOutbound proxy:
                    ValidateProxyOutbound(proxy, index, context);
                    break;
            }
        }
    }

    private static void ValidateUrlTestOutbound(
        UrlTestOutbound urlTest,
        int index,
        ValidationContext context)
    {
        for (var childIndex = 0;
            childIndex < urlTest.Outbounds.Count;
            childIndex++)
        {
            string candidate = urlTest.Outbounds[childIndex];
            ValidateReference(
                candidate,
                context.RouteTargets,
                "SB075",
                $"outbounds[{index}].outbounds[{childIndex}]",
                "urltest 引用了不存在的目标。",
                context.Diagnostics);

            if (context.RouteTargets.Contains(candidate)
                && !context.ProxyOutboundTags.Contains(candidate))
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB076",
                    $"outbounds[{index}].outbounds[{childIndex}]",
                    "urltest 只能引用真实代理节点。"));
            }
        }

        if (urlTest.Outbounds.Count != urlTest.Outbounds.Distinct(
                StringComparer.Ordinal).Count())
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB077",
                $"outbounds[{index}].outbounds",
                "urltest 不能包含重复目标。"));
        }

        if (urlTest.Outbounds.Count < 2)
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB078",
                $"outbounds[{index}].outbounds",
                "urltest 至少需要两个真实代理节点。"));
        }
    }

    private static void ValidateSelectorOutbound(
        SelectorOutbound selector,
        int index,
        ValidationContext context)
    {
        ValidateReferences(selector.Outbounds, context.RouteTargets, "SB003", $"outbounds[{index}].outbounds",
            "selector 引用了不存在的目标。", context.Diagnostics);

        if (selector.Outbounds.Count != selector.Outbounds.Distinct(
                StringComparer.Ordinal).Count())
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB017",
                $"outbounds[{index}].outbounds",
                "selector 不能包含重复目标。"));
        }

        if (selector.Default != null
            && !selector.Outbounds.Contains(
                selector.Default,
                StringComparer.Ordinal))
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB018",
                $"outbounds[{index}].default",
                "selector 默认目标不在 outbounds 中。"));
        }
    }

    private static void ValidateProxyOutbound(
        ProxyOutbound proxy,
        int index,
        ValidationContext context)
    {
        ValidateReference(
            proxy.DomainResolver?.Server,
            context.DnsTags,
            "SB060",
            $"outbounds[{index}].domain_resolver.server",
            "引用了不存在的 DNS server。",
            context.Diagnostics);
        if (proxy.DomainResolver is { } resolver)
        {
            if (context.AddressFamily == AddressFamilyPolicy.Ipv4Only && resolver.Strategy != DnsStrategy.Ipv4Only)
                context.Diagnostics.Add(new("SB061", $"outbounds[{index}].domain_resolver.strategy", "代理节点域名必须使用 ipv4_only 解析策略。"));
            if (resolver.DisableOptimisticCache != true)
                context.Diagnostics.Add(new("SB064", $"outbounds[{index}].domain_resolver.disable_optimistic_cache", "代理节点域名解析必须禁用 optimistic 过期缓存。"));
        }
        if ((context.AddressFamily == AddressFamilyPolicy.Ipv4Only
                || proxy.DomainResolver?.Strategy == DnsStrategy.Ipv4Only)
            && IPAddress.TryParse(proxy.Server, out IPAddress? serverAddress)
            && serverAddress.AddressFamily == AddressFamily.InterNetworkV6)
        {
            context.Diagnostics.Add(new ConfigDiagnostic(
                "SB062",
                $"outbounds[{index}].server",
                "代理节点不能使用 IPv6 字面量地址。"));
        }

        ValidateOutboundTls(proxy, index, context.Diagnostics);
    }

    private static void ValidateOutboundTls(
        ProxyOutbound proxy,
        int index,
        List<ConfigDiagnostic> diagnostics)
    {
        OutboundTls? tls = proxy switch
        {
            VlessOutbound vless => vless.Tls,
            TrojanOutbound trojan => trojan.Tls,
            Hysteria2Outbound hysteria2 => hysteria2.Tls,
            AnyTlsOutbound anyTls => anyTls.Tls,
            TuicOutbound tuic => tuic.Tls,
            _ => null
        };
        if (tls is { Enabled: true }
            && string.IsNullOrWhiteSpace(tls.ServerName))
        {
            diagnostics.Add(new ConfigDiagnostic(
                "SB044",
                $"outbounds[{index}].tls.server_name",
                "TLS server_name 不能为空。"));
        }
        if (tls?.Utls is { Enabled: true } utls
            && utls.Fingerprint != "" && !TlsConfigHelper.IsSupportedFingerprint(utls.Fingerprint))
        {
            diagnostics.Add(new ConfigDiagnostic("SB089", $"outbounds[{index}].tls.utls.fingerprint",
                "uTLS 指纹不在 BoxForge 的等价映射支持范围内。"));
        }
        if (tls?.Reality is { Enabled: true } && (tls.Enabled != true || tls.Utls?.Enabled != true))
        {
            diagnostics.Add(new ConfigDiagnostic("SB090", $"outbounds[{index}].tls.reality",
                "Reality 必须启用 TLS 和有效的 uTLS。"));
        }
    }

    private static void ValidateDnsServers(
        List<DnsServer> servers,
        ValidationContext context)
    {
        for (var index = 0; index < servers.Count; index++)
        {
            DnsServer server = servers[index];
            if (server is HttpsDnsServer httpsServer)
            {
                ValidateReference(
                    httpsServer.Detour,
                    context.RouteTargets,
                    "SB005",
                    $"dns.servers[{index}].detour",
                    "引用了不存在的 outbound 或 endpoint。",
                    context.Diagnostics);
                if (string.IsNullOrWhiteSpace(httpsServer.Tls?.ServerName))
                    context.Diagnostics.Add(new ConfigDiagnostic(
                        "SB054",
                        $"dns.servers[{index}].tls.server_name",
                        "HTTPS DNS TLS server_name 不能为空。"));
            }
            else if (server is TailscaleDnsServer tailscaleServer)
            {
                ValidateReference(
                    tailscaleServer.Endpoint,
                    context.EndpointTags,
                    "SB006",
                    $"dns.servers[{index}].endpoint",
                    "引用了不存在的 Tailscale endpoint。",
                    context.Diagnostics);
            }
            else if (server is FakeIpDnsServer fakeIpServer)
            {
                if (fakeIpServer.Tag != SingboxTags.FakeIpDns)
                    context.Diagnostics.Add(new ConfigDiagnostic("SB094", $"dns.servers[{index}].tag",
                        "FakeIP DNS server 必须使用固定 tag。"));
                if (!CidrHelper.TryParseCanonical(fakeIpServer.Inet4Range, out Cidr inet4)
                    || inet4.Family != System.Net.Sockets.AddressFamily.InterNetwork)
                    context.Diagnostics.Add(new ConfigDiagnostic("SB098", $"dns.servers[{index}].inet4_range",
                        "FakeIP IPv4 范围必须是规范 CIDR。"));
                else if (!FakeIpRangePolicy.HasMinimumCapacity(inet4) || !FakeIpRangePolicy.IsAllowed(inet4))
                    context.Diagnostics.Add(new ConfigDiagnostic("SB098", $"dns.servers[{index}].inet4_range",
                        "FakeIP IPv4 范围必须位于 198.18.0.0/15 且至少包含 1024 个可用地址。"));
                if (fakeIpServer.Inet6Range is { } inet6Range)
                {
                    if (!CidrHelper.TryParseCanonical(inet6Range, out Cidr inet6)
                        || inet6.Family != System.Net.Sockets.AddressFamily.InterNetworkV6)
                        context.Diagnostics.Add(new ConfigDiagnostic("SB098", $"dns.servers[{index}].inet6_range",
                            "FakeIP IPv6 范围必须是规范 CIDR。"));
                    else if (!FakeIpRangePolicy.HasMinimumCapacity(inet6) || !FakeIpRangePolicy.IsAllowed(inet6))
                        context.Diagnostics.Add(new ConfigDiagnostic("SB098", $"dns.servers[{index}].inet6_range",
                            "FakeIP IPv6 范围必须位于 2001:2::/48 且至少包含 1024 个可用地址。"));
                }
            }
        }
    }

    private static void ValidateDnsRules(
        DnsConfig dns,
        ValidationContext context)
    {
        if (!string.IsNullOrEmpty(dns.Final))
        {
            ValidateReference(dns.Final, context.DnsTags, "SB084", "dns.final",
                "引用了不存在的 DNS server。", context.Diagnostics);
        }

        var evaluatedTags = new HashSet<string>(StringComparer.Ordinal);
        var preferredDomainTags = new HashSet<string>(
            dns.Servers.OfType<TailscaleDnsServer>().Select(server => server.Tag!),
            StringComparer.Ordinal);
        for (var index = 0; index < dns.Rules.Count; index++)
            ValidateRule(dns.Rules[index], $"dns.rules[{index}]", isChild: false);

        void ValidateRule(DnsRule rule, string path, bool isChild)
        {
            ValidateReference(
                rule.Server,
                context.DnsTags,
                "SB007",
                $"{path}.server",
                "引用了不存在的 DNS server。",
                context.Diagnostics);

            ValidateReferences(rule.RuleSet, context.RuleSetTags, "SB011", $"{path}.rule_set",
                "引用了不存在的 rule-set。", context.Diagnostics);
            if (rule.PreferredBy != null)
            {
                for (var preferredIndex = 0; preferredIndex < rule.PreferredBy.Count; preferredIndex++)
                {
                    string reference = rule.PreferredBy[preferredIndex];
                    string referencePath = $"{path}.preferred_by[{preferredIndex}]";
                    ValidateReference(reference, context.DnsTags, "SB087", referencePath,
                        "引用了不存在的 DNS server。", context.Diagnostics);
                    if (context.DnsTags.Contains(reference) && !preferredDomainTags.Contains(reference))
                    {
                        context.Diagnostics.Add(new ConfigDiagnostic("SB088", referencePath,
                            "DNS server 不支持 preferred_by 域名匹配。"));
                    }
                }
            }

            // A tagged response only exists after its evaluate rule, including for
            // an evaluate rule that itself consumes an earlier response.
            ValidateReference(rule.MatchResponse, evaluatedTags, "SB086", $"{path}.match_response",
                "必须引用前置 evaluate 规则定义的响应标签。", context.Diagnostics);

            if (rule.Rules is { } children)
                for (int index = 0; index < children.Count; index++)
                    ValidateRule(children[index], $"{path}.rules[{index}]", isChild: true);

            if (isChild)
            {
                if (rule.Action is not null || rule.Tag is not null)
                    context.Diagnostics.Add(new ConfigDiagnostic("SB091", path,
                        "DNS 逻辑规则的子条件不得定义动作或响应标签。"));
                return;
            }

            if (rule.Action == DnsRuleAction.Evaluate
                && string.IsNullOrWhiteSpace(rule.Tag))
            {
                context.Diagnostics.Add(new ConfigDiagnostic(
                    "SB027",
                    $"{path}.tag",
                    "evaluate 响应标签不能为空。"));
            }
            else if (rule.Action == DnsRuleAction.Evaluate && !evaluatedTags.Add(rule.Tag!))
            {
                context.Diagnostics.Add(new ConfigDiagnostic("SB085", $"{path}.tag",
                    "evaluate 响应标签重复。"));
            }
        }
    }

    private static void ValidateDnsAddressMode(SingboxConfig config, ValidationContext context)
    {
        FakeIpDnsServer[] fakeIpServers = config.Dns.Servers.OfType<FakeIpDnsServer>().ToArray();
        bool storesFakeIp = config.Experimental?.CacheFile?.StoreFakeIp == true;
        bool referencesFakeIp = config.Dns.Rules.Any(rule => ReferencesDnsServer(rule, SingboxTags.FakeIpDns));
        if (context.AddressMode == DnsAddressMode.RealIp)
        {
            if (fakeIpServers.Length > 0)
                context.Diagnostics.Add(new("SB094", "dns.servers",
                    "RealIp 模式不得声明 FakeIP DNS server。"));
            if (storesFakeIp)
                context.Diagnostics.Add(new("SB095", "experimental.cache_file.store_fakeip",
                    "RealIp 模式不得启用 store_fakeip。"));
            if (referencesFakeIp)
                context.Diagnostics.Add(new("SB096", "dns.rules",
                    "RealIp 模式不得引用 FakeIP DNS server。"));
            return;
        }

        if (fakeIpServers.Length != 1)
            context.Diagnostics.Add(new("SB094", "dns.servers",
                "FakeIp 模式必须声明唯一的 FakeIP DNS server。"));
        if (!storesFakeIp)
            context.Diagnostics.Add(new("SB095", "experimental.cache_file.store_fakeip",
                "FakeIp 模式必须启用 store_fakeip。"));
        if (!referencesFakeIp)
            context.Diagnostics.Add(new("SB096", "dns.rules",
                "FakeIp 模式必须生成指向 FakeIP server 的 DNS route 规则。"));
        if (config.Dns.Final == SingboxTags.FakeIpDns)
            context.Diagnostics.Add(new("SB096", "dns.final",
                "FakeIP DNS server 不能作为 dns.final。"));
        if (fakeIpServers.Length == 1 && context.AddressFamily == AddressFamilyPolicy.Ipv4Only
            && fakeIpServers[0].Inet6Range is not null)
            context.Diagnostics.Add(new("SB098", "dns.servers",
                "Ipv4Only 的 FakeIP server 不得声明 inet6_range。"));
        if (fakeIpServers.Length == 1 && context.AddressFamily == AddressFamilyPolicy.DualStack
            && fakeIpServers[0].Inet6Range is null)
            context.Diagnostics.Add(new("SB098", "dns.servers",
                "DualStack 的 FakeIP server 必须声明 inet6_range。"));

        foreach (FakeIpDnsServer server in fakeIpServers)
            foreach (string? value in new[] { server.Inet4Range, server.Inet6Range })
                if (CidrHelper.TryParseCanonical(value, out Cidr range))
                {
                    for (int index = 0; index < config.Inbounds.Count; index++)
                        if (config.Inbounds[index].Type == "tun" && config.Inbounds[index].Address is { } addresses
                            && addresses.Any(address => CidrHelper.TryParseAddressPrefix(address, out Cidr tun)
                                && CidrHelper.Overlaps(range, tun)))
                            context.Diagnostics.Add(new("SB098", $"inbounds[{index}].address",
                                "TUN 地址不能与 FakeIP 范围重叠。"));
                    for (int index = 0; index < config.Dns.Servers.Count; index++)
                        if (config.Dns.Servers[index] is HttpsDnsServer resolver
                            && IPAddress.TryParse(resolver.Server, out var address) && range.Contains(address))
                            context.Diagnostics.Add(new("SB098", $"dns.servers[{index}].server",
                                "DNS resolver 地址不能位于 FakeIP 范围内。"));
                }

        bool domesticTerminalSeen = false;
        for (var index = 0; index < config.Dns.Rules.Count; index++)
        {
            DnsRule rule = config.Dns.Rules[index];
            string path = $"dns.rules[{index}]";
            if (rule.RuleSet is { Count: 1 } && rule.RuleSet[0] == RuleSetTags.Cn && rule.Invert != true
                && rule.Action == DnsRuleAction.Predefined && rule.Rcode == DnsResponseCode.ServerFailure
                && rule.QueryType is null && rule.Type is null && rule.Rules is not { Count: > 0 }
                && HasUnrestrictedDnsScope(rule with { RuleSet = null }))
                domesticTerminalSeen = true;
            if (rule.Server == SingboxTags.FakeIpDns && rule.Action is not (null or DnsRuleAction.Route))
                context.Diagnostics.Add(new("SB097", $"{path}.action",
                    "FakeIP DNS server 只能用于 route 动作。"));
            if (rule.Server == SingboxTags.FakeIpDns && rule.Action is null or DnsRuleAction.Route)
            {
                int permittedTypes = context.AddressFamily == AddressFamilyPolicy.Ipv4Only ? 1 : 3;
                if ((PossibleQueryTypes(rule) & ~permittedTypes) != 0)
                    context.Diagnostics.Add(new("SB096", path,
                        "FakeIP 规则必须限定为当前地址族的 A/AAAA 查询。"));
                if (ReferencesRuleSet(rule, RuleSetTags.Cn)
                    || (!HasRuleSetScope(rule) && context.RuleSetTags.Contains(RuleSetTags.Cn) && !domesticTerminalSeen))
                    context.Diagnostics.Add(new("SB096", path,
                        "FakeIP 规则不得匹配 cn，且全局 FakeIP 必须位于国内解析池终止规则之后。"));
            }
        }
    }

    private static bool ReferencesDnsServer(DnsRule rule, string tag) =>
        rule.Server == tag || (rule.Rules?.Any(child => ReferencesDnsServer(child, tag)) ?? false);

    // Bit sets represent A, AAAA and every other query type. Non-query predicates
    // cannot narrow these sets. An inverted compound predicate may match any type.
    private static int PossibleQueryTypes(DnsRule rule)
    {
        if (rule.Invert == true) return 7;
        if (rule.Type == RouteRuleType.Logical)
        {
            if (rule.Rules is not { Count: > 0 } children) return 7;
            return rule.Mode == RouteLogicalMode.And
                ? children.Aggregate(7, (types, child) => types & PossibleQueryTypes(child))
                : children.Aggregate(0, (types, child) => types | PossibleQueryTypes(child));
        }
        return rule.QueryType is { Count: > 0 } queries
            ? queries.Aggregate(0, (types, query) => types | (query.ToUpperInvariant() switch { "A" => 1, "AAAA" => 2, _ => 4 }))
            : 7;
    }

    private static bool ReferencesRuleSet(DnsRule rule, string tag) =>
        rule.RuleSet?.Contains(tag) == true || (rule.Rules?.Any(child => ReferencesRuleSet(child, tag)) ?? false);

    private static bool HasRuleSetScope(DnsRule rule) =>
        rule.Invert != true && (rule.Type == RouteRuleType.Logical
            ? rule.Rules is { Count: > 0 } children && (rule.Mode == RouteLogicalMode.And
                ? children.Any(HasRuleSetScope) : children.All(HasRuleSetScope))
            : rule.RuleSet is { Count: > 0 });

    private static void ValidateRuleSetHttpClients(
        List<SingboxRuleSet> ruleSets,
        ValidationContext context)
    {
        for (var index = 0; index < ruleSets.Count; index++)
        {
            SingboxRuleSet ruleSet = ruleSets[index];

            if (ruleSet.Type == RuleSetType.Remote)
            {
                ValidateReference(
                    ruleSet.HttpClient,
                    context.HttpClientTags,
                    "SB016",
                    $"route.rule_set[{index}].http_client",
                    "引用了不存在的 HTTP client。",
                    context.Diagnostics);
            }
        }
    }

    private static void ValidateCacheFile(
        CacheFileConfig? cacheFile,
        List<ConfigDiagnostic> diagnostics)
    {
        if (cacheFile is not { Enabled: true })
        {
            return;
        }

        if (cacheFile.CacheId is not { Length: 64 }
            || cacheFile.CacheId.Any(character => !Uri.IsHexDigit(character)))
        {
            diagnostics.Add(new ConfigDiagnostic(
                "SB059",
                "experimental.cache_file.cache_id",
                "cache_id 必须是完整的 64 位 SHA-256 十六进制字符串。"));
        }
    }

    private static void ValidateDnsAddressFamilyGuard(SingboxConfig config, ValidationContext context)
    {
        if (context.AddressFamily == AddressFamilyPolicy.DualStack) return;
        if (config.Dns.Strategy != DnsStrategy.Ipv4Only)
            context.Diagnostics.Add(new("SB082", "dns.strategy", "Ipv4Only 必须使用 ipv4_only DNS 策略。"));
        DnsRule? first = config.Dns.Rules.FirstOrDefault();
        if (first is null || first.Action != DnsRuleAction.Predefined || first.Rcode != DnsResponseCode.NoError
            || first.QueryType is not { Count: 1 } || first.QueryType[0] != "AAAA"
            || !HasUnrestrictedDnsScope(first)
            || first.Type is not null || first.Mode is not null || first.Rules is { Count: > 0 }
            || first.Invert == true || first.DefaultInterfaceAddress is { Count: > 0 })
            context.Diagnostics.Add(new ConfigDiagnostic("SB082", "dns.rules[0]",
                "Ipv4Only 必须首先无条件以空 NOERROR 响应拦截 AAAA 查询。"));
    }

    private static bool HasUnrestrictedDnsScope(DnsRule rule) =>
        rule.RuleSet is not { Count: > 0 } && rule.Domain is not { Count: > 0 }
        && rule.DomainSuffix is not { Count: > 0 } && rule.DomainRegex is not { Count: > 0 }
        && rule.PreferredBy is not { Count: > 0 }
        && rule.MatchResponse is null && rule.ResponseRcode is null && rule.IpCidr is not { Count: > 0 }
        && rule.DefaultInterfaceAddress is not { Count: > 0 };

    private sealed record ValidationContext(
        List<ConfigDiagnostic> Diagnostics,
        HashSet<string> RouteTargets,
        HashSet<string> ProxyOutboundTags,
        HashSet<string> EndpointTags,
        HashSet<string> DnsTags,
        HashSet<string> HttpClientTags,
        HashSet<string> RuleSetTags,
        HashSet<string> InboundTags,
        bool AutoRedirectEnabled,
        AddressFamilyPolicy AddressFamily,
        DnsAddressMode AddressMode);

    private static HashSet<string> CollectRuleSetTags(
        List<SingboxRuleSet> ruleSets,
        List<ConfigDiagnostic> diagnostics)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        for (var ruleSetIndex = 0; ruleSetIndex < ruleSets.Count; ruleSetIndex++)
        {
            List<string>? tags = ruleSets[ruleSetIndex].Tag;
            if (tags == null || tags.Count == 0)
            {
                diagnostics.Add(new ConfigDiagnostic(
                    "SB008",
                    $"route.rule_set[{ruleSetIndex}].tag",
                    "标签不能为空。"));
                continue;
            }

            for (var tagIndex = 0; tagIndex < tags.Count; tagIndex++)
            {
                string tag = tags[tagIndex];
                string path = tags.Count == 1
                    ? $"route.rule_set[{ruleSetIndex}].tag"
                    : $"route.rule_set[{ruleSetIndex}].tag[{tagIndex}]";
                CollectTag(tag, path, result, diagnostics);
            }
        }

        return result;
    }

    private static HashSet<string> CollectUniqueRequiredTags(
        IEnumerable<string?> tags,
        string path,
        List<ConfigDiagnostic> diagnostics)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var tag in tags)
        {
            CollectTag(tag, $"{path}[{index}].tag", result, diagnostics);
            index++;
        }

        return result;
    }

    private static void CollectTag(
        string? tag,
        string path,
        HashSet<string> tags,
        List<ConfigDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(tag))
            diagnostics.Add(new ConfigDiagnostic("SB008", path, "标签不能为空。"));
        else if (!tags.Add(tag))
            diagnostics.Add(new ConfigDiagnostic("SB009", path, "标签重复。"));
    }

    private static void ValidateEndpointTagCollisions(
        IEnumerable<string?> tags,
        HashSet<string> outboundTags,
        List<ConfigDiagnostic> diagnostics)
    {
        var index = 0;
        foreach (var tag in tags)
        {
            if (!string.IsNullOrWhiteSpace(tag) && outboundTags.Contains(tag))
            {
                diagnostics.Add(new ConfigDiagnostic(
                    "SB009",
                    $"endpoints[{index}].tag",
                    "标签与 outbound tag 重复。"));
            }

            index++;
        }
    }

    private static void ValidateRouteRules(
        List<RouteRule> rules,
        ValidationContext context,
        string path = "route.rules")
    {
        for (var index = 0; index < rules.Count; index++)
        {
            RouteRule rule = rules[index];
            string rulePath = $"{path}[{index}]";
            if (rule.Action == RouteRuleAction.Bypass && rule.Outbound is null && !context.AutoRedirectEnabled)
                context.Diagnostics.Add(new ConfigDiagnostic("SB093", $"{rulePath}.action",
                    "无 outbound 的 bypass 必须启用 TUN auto_redirect。"));
            ValidateReference(rule.Outbound, context.RouteTargets, "SB010", $"{rulePath}.outbound",
                "引用了不存在的 outbound 或 endpoint。", context.Diagnostics);
            ValidateReferences(rule.RuleSet, context.RuleSetTags, "SB011", $"{rulePath}.rule_set",
                "引用了不存在的 rule-set。", context.Diagnostics);

            ValidateReferences(rule.PreferredBy, context.RouteTargets, "SB065", $"{rulePath}.preferred_by",
                "引用了不存在的 outbound 或 endpoint。", context.Diagnostics);
            ValidateReferences(rule.Inbound, context.InboundTags, "SB034", $"{rulePath}.inbound",
                "引用了不存在的 inbound。", context.Diagnostics);
            if (rule.Rules is { } children)
                ValidateRouteRules(children, context, $"{rulePath}.rules");
        }
    }

    private static void ValidateReferences(
        List<string>? references,
        HashSet<string> availableTags,
        string code,
        string path,
        string message,
        List<ConfigDiagnostic> diagnostics)
    {
        if (references is null) return;
        for (var index = 0; index < references.Count; index++)
        {
            ValidateReference(references[index], availableTags, code, $"{path}[{index}]", message, diagnostics);
        }
    }

    private static void ValidateReference(
        string? reference,
        HashSet<string> availableTags,
        string code,
        string path,
        string message,
        List<ConfigDiagnostic> diagnostics)
    {
        if (reference != null && !availableTags.Contains(reference))
        {
            diagnostics.Add(new ConfigDiagnostic(code, path, message));
        }
    }
}
