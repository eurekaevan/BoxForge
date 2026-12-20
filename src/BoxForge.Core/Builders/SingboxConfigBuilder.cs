using BoxForge.Builders.Components;
using BoxForge.Configuration;
using BoxForge.Models.Singbox;
using BoxForge.Models.Intermediate;

namespace BoxForge.Builders;

internal interface ISingboxConfigBuilder
{
    SingboxConfig Build(ConfigurationPlan plan, string? cacheId);
}

internal sealed class SingboxConfigBuilder : ISingboxConfigBuilder
{
    public SingboxConfig Build(ConfigurationPlan plan, string? cacheId)
    {
        plan.Validate();
        var endpoints = TailscaleEndpointBuilder.Emit(
            plan.TaildropDirectory,
            plan.TailscaleEndpointEnabled,
            plan.TailscaleAcceptRoutes,
            plan.TailscaleOnDemand);
        var services = SingboxApiServiceBuilder.Emit(plan.ApiServiceEnabled, plan.ApiListenPort);
        var httpClients = plan.HttpClients.Select(client => new HttpClientConfig
        {
            Tag = client.Name,
            Detour = client.Detour,
            DomainResolver = SingboxResolverEmitter.Emit(client.Resolver)
        }).ToList();
        var profiles = SingboxGroupEmitter.Emit(plan.Groups);
        List<Outbound> orderedOutbounds =
        [
            profiles.MainOutbound,
            .. profiles.RegionOutbounds,
            .. profiles.RegionAutoOutbounds,
            .. profiles.ServiceOutbounds,
            .. plan.Nodes.Select(node => SingboxNodeEmitter.Emit(node) with
            {
                DomainResolver = plan.NodeResolvers.TryGetValue(node.Name, out var resolver)
                    ? SingboxResolverEmitter.Emit(resolver) : null
            })
        ];
        orderedOutbounds.Add(profiles.DirectOutbound with
        {
            DomainResolver = SingboxResolverEmitter.Emit(plan.DirectResolver)
        });

        return new SingboxConfig
        {
            Log = new LogConfig { Level = FormatLogLevel(plan.LogLevel), Timestamp = true },
            Dns = SingboxDnsEmitter.Emit(plan.Dns),
            HttpClients = httpClients,
            Inbounds = InboundBuilder.Emit(plan.Tun),
            Endpoints = endpoints.Count > 0 ? endpoints : null,
            Outbounds = orderedOutbounds,
            Route = SingboxRouteEmitter.Emit(plan.Route),
            Services = services.Count > 0 ? services : null,
            Experimental = ExperimentalBuilder.Build(cacheId, plan.Dns.AddressMode)
        };
    }

    private static string FormatLogLevel(SingboxLogLevel level) => level switch
    {
        SingboxLogLevel.Trace => "trace",
        SingboxLogLevel.Debug => "debug",
        SingboxLogLevel.Info => "info",
        SingboxLogLevel.Warn => "warn",
        SingboxLogLevel.Error => "error",
        SingboxLogLevel.Fatal => "fatal",
        SingboxLogLevel.Panic => "panic",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };
}
