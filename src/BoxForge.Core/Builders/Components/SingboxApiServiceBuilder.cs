using BoxForge.Configuration;
using BoxForge.Models.Singbox;

namespace BoxForge.Builders.Components;

internal static class SingboxApiServiceBuilder
{
    private const string ListenAddress = "127.0.0.1";

    internal static List<SingboxService> Emit(bool enabled, int listenPort = 9090)
    {
        if (!enabled)
        {
            return [];
        }

        return
        [
            new ApiService
            {
                Tag = SingboxTags.ApiService,
                Listen = ListenAddress,
                ListenPort = listenPort,
                AccessControlAllowOrigin =
                [
                    $"http://{ListenAddress}:{listenPort}",
                    $"http://localhost:{listenPort}"
                ],
                AccessControlAllowPrivateNetwork = false,
                Dashboard = new ApiDashboardConfig
                {
                    Enabled = true,
                    Path = "dashboard",
                    HttpClient = HttpClientTags.DashboardDirect
                }
            }
        ];
    }
}
