using BoxForge.Configuration;
using BoxForge.Helpers;
using BoxForge.Models.Intermediate;

namespace BoxForge.Builders.Components;

internal static class RouteProfileBuilder
{
    internal static RoutePlan Plan(ResolvedProfile profile, string? stunProxyOutbound = null)
    {
        var ruleSets = profile.RuleSets.Select(source =>
        {
            if (!GoDurationHelper.TryNormalizePositiveExtendedDuration(source.UpdateInterval, out string interval))
                throw new InvalidOperationException("已校验的规则源时长无效。");
            string url = source.Tags.Length == 1
                ? source.Url.Replace("{tag}", source.Tags[0], StringComparison.Ordinal) : source.Url;
            return new RuleSetPlan(source.Tags, url, interval);
        }).ToList();
        foreach (var service in profile.Services.Where(service => !service.Domain.IsEmpty))
            ruleSets.Add(new RuleSetPlan([service.DomainTag], null, null,
                [.. service.Domain.Select(domain => domain.ToLowerInvariant())]));
        string controlResolver = profile.Dns.ControlResolver == DnsControlResolver.DomesticPrimary
            ? SingboxTags.DirectAliDns : SingboxTags.DirectAliDnsSecondary;
        return new RoutePlan(profile.Dns.AddressFamily, profile.Features.Tailscale.Enabled,
            SingboxTags.MainProxyGroup, HttpClientTags.RuleSetProxy,
            new DomainResolverPlan(controlResolver, profile.Dns.AddressFamily, true), ruleSets,
            profile.Route.Sniff.Timeout,
            profile.Route.Sniff.ExcludedPorts,
            DomainBlockPlan.FromProfile(profile.Route.Block),
            [.. profile.Services.OrderByDescending(service => service.PrecedesDomesticRoutes)
                .Select(service => new ServiceRoutePlan(service.Id, service.MatchRuleSets, service.Name,
                    service.PrecedesDomesticRoutes, service.ProcessName))])
        {
            Stun = StunPolicyPlan.FromProfile(profile.Privacy, stunProxyOutbound)
        };
    }
}
