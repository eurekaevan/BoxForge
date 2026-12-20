using System.Collections.Immutable;
using BoxForge.Builders.Components;
using BoxForge.Configuration;
using BoxForge.Exceptions;
using BoxForge.Models;
using BoxForge.Models.Intermediate;

namespace BoxForge.Builders;

internal static class ConfigurationPlanner
{
    internal static ConfigurationPlan Plan(NodeCatalog nodes, ResolvedProfile profile)
    {
        for (int index = 0; index < nodes.Names.Count; index++)
            if (profile.IsReservedTag(nodes.Names[index]))
                throw new ConfigValidationException([
                    new ConfigDiagnostic("IR009", $"plan.nodes[{index}].name", "节点名称与保留名称冲突。")]);
        var groups = ProfilePlanner.PlanGroups(nodes, profile);
        var dns = DnsProfileBuilder.Plan(profile);
        bool apiEnabled = profile.Features.Api.Enabled;
        string defaultProxy = groups.Regions.FirstOrDefault(region => region.Name == groups.Main.Preferred)?.Preferred
            ?? groups.Main.Preferred;
        string? stunProxy = null;
        var allow = profile.Privacy.StunAllow;
        bool hasStunAllow = profile.Privacy.BlockStun
            && (!allow.Domain.IsEmpty || !allow.DomainSuffix.IsEmpty || !allow.IpCidr.IsEmpty || !allow.ProcessName.IsEmpty);
        if (hasStunAllow && allow.Outbound == StunAllowOutbound.Proxy && defaultProxy != SingboxTags.DirectOutbound)
            stunProxy = allow.ProxyGroup is { } id ? profile.Services.Single(service => service.Id == id).Name : defaultProxy;
        var route = RouteProfileBuilder.Plan(profile, stunProxy);
        var clients = new List<HttpClientPlan>
        {
            new(HttpClientTags.RuleSetProxy, defaultProxy, route.DefaultDomainResolver)
        };
        if (apiEnabled)
            clients.Add(new HttpClientPlan(HttpClientTags.DashboardDirect, null, route.DefaultDomainResolver));
        TunProfile tun = profile.Route.Tun;
        TailscaleFeature tailscale = profile.Features.Tailscale;
        return new ConfigurationPlan(profile.Platform, profile.Dns.AddressFamily, profile.Dns.SelectionMode, profile.Tuning.UrlTestInterval,
            new TunPlan(tun.Addresses, tun.AutoRedirect, tun.MultiQueue, tun.StrictRoute),
            nodes.Nodes.Select(node => OutboundTuningPolicy.Apply(node, profile.Tuning)).ToArray(),
            groups, dns, route, tailscale.Enabled, tailscale.TaildropDirectory, apiEnabled, clients)
        {
            LogLevel = profile.Log.Level,
            TailscaleAcceptRoutes = tailscale.AcceptRoutes,
            TailscaleOnDemand = tailscale.OnDemand,
            ApiListenPort = profile.Features.Api.ListenPort,
            DirectResolver = route.DefaultDomainResolver with { PreferIpv4 = true },
            NodeResolvers = nodes.Nodes.Where(node => node.AddressFamily == AddressFamilyPolicy.Ipv4Only
                    && profile.Dns.AddressFamily == AddressFamilyPolicy.DualStack)
                .DistinctBy(node => node.Name, StringComparer.Ordinal)
                .ToImmutableDictionary(node => node.Name,
                    _ => route.DefaultDomainResolver with { AddressFamily = AddressFamilyPolicy.Ipv4Only }, StringComparer.Ordinal)
        };
    }
}
