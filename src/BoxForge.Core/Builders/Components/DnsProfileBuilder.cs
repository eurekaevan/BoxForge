using System.Collections.Immutable;
using BoxForge.Configuration;
using BoxForge.Models.Intermediate;

namespace BoxForge.Builders.Components;

internal static class DnsProfileBuilder
{
    internal static DnsPlan Plan(ResolvedProfile profile)
    {
        DnsProfile dns = profile.Dns;
        DnsResolversProfile endpoints = dns.Resolvers;
        List<DnsHttpsResolverPlan> resolvers =
        [
            CreateResolver(SingboxTags.DirectAliDns, endpoints.DomesticPrimary),
            CreateResolver(SingboxTags.DirectAliDnsSecondary, endpoints.DomesticSecondary),
            CreateResolver(SingboxTags.ProxyCloudflareDns, endpoints.ProxyPrimary, SingboxTags.MainProxyGroup),
            CreateResolver(SingboxTags.ProxyGoogleDns, endpoints.ProxySecondary, SingboxTags.MainProxyGroup)
        ];
        var pools = ImmutableArray.CreateBuilder<DnsResolverPoolPlan>();
        var services = profile.Services.Where(service => service.HasDnsRules)
            .OrderByDescending(service => service.PrecedesDomesticRoutes).ToArray();
        foreach (var service in services)
        {
            string primary = SingboxTags.ServiceDns(service.Id, "cloudflare");
            string secondary = SingboxTags.ServiceDns(service.Id, "google");
            resolvers.Add(CreateResolver(primary, endpoints.ProxyPrimary, service.Name));
            resolvers.Add(CreateResolver(secondary, endpoints.ProxySecondary, service.Name));
            pools.Add(new DnsResolverPoolPlan(DnsPoolKind.Service, service.MatchRuleSets, primary, secondary, service.Id));
        }
        pools.Insert(services.Count(service => service.PrecedesDomesticRoutes),
            new DnsResolverPoolPlan(DnsPoolKind.Domestic, [RuleSetTags.Cn],
                SingboxTags.DirectAliDns, SingboxTags.DirectAliDnsSecondary));
        pools.Add(new DnsResolverPoolPlan(DnsPoolKind.Global, default,
            SingboxTags.ProxyCloudflareDns, SingboxTags.ProxyGoogleDns));
        FakeIpProfile fakeIp = dns.FakeIp;
        return new DnsPlan(dns.AddressFamily, dns.SelectionMode,
            resolvers, profile.Features.Tailscale.Enabled,
            SingboxTags.ProxyCloudflareDns,
            dns.Timeout, dns.CacheCapacity,
            DomainBlockPlan.FromProfile(profile.Route.Block))
        {
            AddressMode = dns.AddressMode,
            LocalDomainSuffixes = [.. dns.LocalDomainSuffixes.Select(suffix => suffix.ToLowerInvariant())],
            FakeIp = dns.AddressMode == DnsAddressMode.FakeIp
                ? new FakeIpPlan(fakeIp.Inet4Range, fakeIp.Inet6Range,
                    [.. fakeIp.RealIpDomains.Select(domain => domain.ToLowerInvariant())],
                    [.. fakeIp.RealIpDomainSuffixes.Select(domain => domain.ToLowerInvariant())])
                : null,
            Pools = pools.ToImmutable()
        };
    }

    private static DnsHttpsResolverPlan CreateResolver(
        string name, DnsResolverEndpoint resolver, string? detour = null) =>
        new(name, resolver.Server, resolver.ServerName, detour);
}
