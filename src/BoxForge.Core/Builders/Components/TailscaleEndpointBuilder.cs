using BoxForge.Configuration;
using BoxForge.Models.Singbox;

namespace BoxForge.Builders.Components;

internal static class TailscaleEndpointBuilder
{
    internal static List<Endpoint> Emit(string taildropDirectory, bool enabled, bool acceptRoutes = true, bool onDemand = true)
    {
        if (!enabled)
        {
            return [];
        }

        return
        [
            new TailscaleEndpoint
            {
                Tag = SingboxTags.TailscaleEndpoint,
                StateDirectory = SingboxTags.TailscaleStateDirectory,
                AcceptRoutes = acceptRoutes,
                OnDemand = onDemand,
                TaildropDirectory = taildropDirectory
            }
        ];
    }
}
