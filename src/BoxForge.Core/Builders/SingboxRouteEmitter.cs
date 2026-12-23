using BoxForge.Configuration;
using BoxForge.Helpers;
using BoxForge.Models.Intermediate;
using BoxForge.Models.Singbox;

namespace BoxForge.Builders;

internal static class SingboxRouteEmitter
{
    internal static RouteConfig Emit(RoutePlan plan)
    {
        var route = new RouteConfig
        {
            AutoDetectInterface = true,
            Final = plan.FinalOutbound,
            DefaultHttpClient = plan.DefaultHttpClient,
            DefaultDomainResolver = SingboxResolverEmitter.Emit(plan.DefaultDomainResolver)
        };
        route.RuleSet.AddRange(plan.RuleSets.Select(source => source.Domain.IsDefault ? new SingboxRuleSet
        {
            Tag = [.. source.Tags],
            Type = RuleSetType.Remote,
            Format = RuleSetFormat.Binary,
            Url = source.Url,
            UpdateInterval = source.UpdateInterval
        } : new SingboxRuleSet
        {
            Tag = [.. source.Tags],
            Type = RuleSetType.Inline,
            Rules = [new RouteRule { Domain = [.. source.Domain] }]
        }));
        List<RouteRule> rules = route.Rules;
        // TUN handles DNS natively; retain an explicit port 53 fallback for TCP and UDP.
        rules.Add(new RouteRule { Inbound = [SingboxTags.TunInbound], Port = [53], Action = RouteRuleAction.HijackDns });
        if (plan.AddressFamily == AddressFamilyPolicy.Ipv4Only)
            rules.Add(new RouteRule { IpVersion = 6, Action = RouteRuleAction.Reject });
        if (plan.TailscaleEnabled)
            rules.Add(new RouteRule
            {
                Inbound = [SingboxTags.TunInbound],
                PreferredBy = [SingboxTags.TailscaleEndpoint],
                Action = RouteRuleAction.Route,
                Outbound = SingboxTags.TailscaleEndpoint
            });
        rules.Add(new RouteRule
        {
            Type = RouteRuleType.Logical,
            Mode = RouteLogicalMode.And,
            Rules =
            [
                new RouteRule { Inbound = [SingboxTags.TunInbound], Network = ["tcp"] },
                .. plan.SniffExcludedPorts.IsEmpty ? Array.Empty<RouteRule>()
                    : [new RouteRule { Port = [.. plan.SniffExcludedPorts], Invert = true }]
            ],
            Action = RouteRuleAction.Sniff,
            Sniffer = ["http", "tls"],
            Timeout = plan.SniffTimeout
        });
        rules.Add(new RouteRule
        {
            Inbound = [SingboxTags.TunInbound],
            Network = ["udp"],
            Action = RouteRuleAction.Sniff,
            Sniffer = plan.Stun.BlockStun ? ["quic", "stun"] : ["quic"],
            Timeout = plan.SniffTimeout
        });
        StunPolicyPlan stunPolicy = plan.Stun;
        var stun = new RouteRule
        {
            Inbound = [SingboxTags.TunInbound],
            Protocol = ["stun"],
            Network = ["udp"]
        };
        bool hasAllow = stunPolicy.HasAllow
            && (stunPolicy.Outbound != StunAllowOutbound.Proxy || stunPolicy.ProxyOutbound is not null);
        if (hasAllow)
        {
            // Reject STUN only when neither the destination nor the process matches.
            List<RouteRule> unmatched = [stun];
            if (stunPolicy.HasTargets)
                unmatched.Add(new RouteRule
                {
                    Domain = stunPolicy.Domain.IsEmpty ? null : [.. stunPolicy.Domain.Select(d => d.ToLowerInvariant())],
                    DomainSuffix = stunPolicy.DomainSuffix.IsEmpty ? null : [.. stunPolicy.DomainSuffix.Select(d => d.ToLowerInvariant())],
                    IpCidr = stunPolicy.IpCidr.IsEmpty ? null : [.. stunPolicy.IpCidr],
                    Invert = true
                });
            if (!stunPolicy.ProcessName.IsEmpty)
                unmatched.Add(new RouteRule { ProcessName = [.. stunPolicy.ProcessName], Invert = true });
            rules.Add(new RouteRule
            {
                Type = RouteRuleType.Logical,
                Mode = RouteLogicalMode.And,
                Rules = unmatched,
                Action = RouteRuleAction.Reject
            });
        }
        else if (stunPolicy.BlockStun)
            rules.Add(stun with { Action = RouteRuleAction.Reject });
        rules.Add(new RouteRule { RuleSet = [RuleSetTags.Ads], Action = RouteRuleAction.Reject });
        if (!plan.Block.IsEmpty)
            rules.Add(new RouteRule
            {
                Domain = plan.Block.Domain.IsEmpty ? null : [.. plan.Block.Domain.Select(domain => domain.ToLowerInvariant())],
                DomainSuffix = plan.Block.DomainSuffix.IsEmpty ? null : [.. plan.Block.DomainSuffix.Select(domain => domain.ToLowerInvariant())],
                DomainRegex = DomainNameHelper.WildcardsToGoRegex(plan.Block.DomainWildcard),
                Action = RouteRuleAction.Reject
            });
        if (hasAllow && stunPolicy.Outbound != StunAllowOutbound.Route)
            rules.Add(stun with
            {
                Action = RouteRuleAction.Route,
                Outbound = stunPolicy.Outbound == StunAllowOutbound.Direct
                    ? SingboxTags.DirectOutbound : stunPolicy.ProxyOutbound
            });
        AddDirect(new RouteRule { IpIsPrivate = true });
        AddServices(priority: true);
        foreach (string scope in new[] { RuleSetTags.Cn, RuleSetTags.CnIp })
            AddDirect(new RouteRule { RuleSet = [scope] });
        AddServices(priority: false);
        return route;

        void AddServices(bool priority)
        {
            var services = plan.Services.Where(service => service.PrecedesDomesticRoutes == priority);
            foreach (var service in services.Where(service => !service.ProcessName.IsEmpty))
                rules.Add(new RouteRule { ProcessName = [.. service.ProcessName], Action = RouteRuleAction.Route, Outbound = service.Outbound });
            foreach (var service in services.Where(service => !service.RuleSets.IsEmpty))
                rules.Add(new RouteRule { RuleSet = [.. service.RuleSets], Action = RouteRuleAction.Route, Outbound = service.Outbound });
        }

        void AddDirect(RouteRule matcher) =>
            rules.Add(matcher with { Action = RouteRuleAction.Route, Outbound = SingboxTags.DirectOutbound });
    }
}
