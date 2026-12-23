using BoxForge.Exceptions;
using BoxForge.Models.Intermediate;
using BoxForge.Builders;
using BoxForge.Builders.Components;
using BoxForge.Configuration;
using BoxForge.Converters;
using BoxForge.Models;
using BoxForge.Models.Singbox;
using BoxForge.Parsers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BoxForge.Tests;

[TestFixture]
public sealed class ProfilePlannerTests
{
    [TestCase("Proxy")]
    [TestCase("Direct")]
    [TestCase("Route")]
    public void StunAllowRejectsOnlyUnmatchedStunAndHonorsDomainBlocks(string outbound)
    {
        var patch = JsonNode.Parse("""
            {"privacy":{"stun_allow":{
              "domain":{"append":["Stun.Example.com"]},
              "domain_suffix":{"append":["games.example.com"]},
              "ip_cidr":{"append":["192.0.2.0/24","2001:db8::/32"]}
            }}}
            """)!.AsObject();
        patch["privacy"]!["stun_allow"]!["outbound"] = outbound;
        var settings = BoxForgeProfile.Default.Resolve(TargetPlatform.Windows, patch);
        var plan = ConfigurationPlanner.Plan(CreateCatalog("US01", "US02"), settings);
        var config = new SingboxConfigBuilder().Build(plan, null);
        var rules = config.Route.Rules;
        int sniff = rules.FindIndex(r => r.Sniffer?.Contains("stun") == true);
        Assert.That(sniff, Is.GreaterThanOrEqualTo(0));
        var reject = rules[sniff + 1];
        Assert.That(reject.Action, Is.EqualTo(RouteRuleAction.Reject));
        Assert.That(reject.Mode, Is.EqualTo(RouteLogicalMode.And));
        Assert.That(reject.Rules, Has.Count.EqualTo(3));
        var match = reject.Rules!;
        Assert.That(match[0].Protocol, Is.EqualTo(new[] { "stun" }));
        Assert.That(match[0].Network, Is.EqualTo(new[] { "udp" }));
        Assert.That(match[0].Inbound, Is.EqualTo(new[] { SingboxTags.TunInbound }));
        Assert.That(match[1].Invert, Is.True);
        Assert.That(match[1].Domain, Is.EqualTo(new[] { "stun.example.com" }));
        Assert.That(match[1].DomainSuffix, Is.EqualTo(new[] { "games.example.com" }));
        Assert.That(match[1].IpCidr, Is.EqualTo(new[] { "192.0.2.0/24", "2001:db8::/32" }));
        Assert.That(match[2].Invert, Is.True);
        Assert.That(match[2].ProcessName, Is.EqualTo(new[] { "Warframe.x64.exe" }));
        int forced = rules.FindIndex(r => r.Protocol?.Contains("stun") == true);
        if (outbound == "Route")
        {
            Assert.That(forced, Is.EqualTo(-1));
            return;
        }
        Assert.That(forced, Is.GreaterThan(rules.FindIndex(r => r.RuleSet?.Contains(RuleSetTags.Ads) == true)));
        Assert.That(forced, Is.GreaterThan(rules.FindIndex(r => r.DomainRegex != null)));
        Assert.That(forced, Is.LessThan(rules.FindIndex(r => r.IpIsPrivate == true)));
        Assert.That(rules[forced].Action, Is.EqualTo(RouteRuleAction.Route));
        Assert.That(rules[forced].Outbound, Is.EqualTo(outbound == "Direct"
            ? SingboxTags.DirectOutbound : config.HttpClients.Single().Detour));
    }

    [TestCase(TargetPlatform.Windows, StunAllowOutbound.Route)]
    [TestCase(TargetPlatform.Linux, StunAllowOutbound.Proxy)]
    [TestCase(TargetPlatform.Android, StunAllowOutbound.Proxy)]
    public void StunDefaultsArePlatformSpecific(TargetPlatform platform, StunAllowOutbound expected)
    {
        var settings = BoxForgeProfile.Default.Resolve(platform);
        Assert.That(settings.Privacy.StunAllow.Outbound, Is.EqualTo(expected));
        var rules = SingboxRouteEmitter.Emit(ConfigurationPlanner.Plan(CreateCatalog("US01"), settings).Route).Rules;
        if (platform != TargetPlatform.Windows)
        {
            Assert.That(rules.Single(r => r.Protocol?.Contains("stun") == true).Action, Is.EqualTo(RouteRuleAction.Reject));
            return;
        }
        Assert.That(rules.Any(r => r.Protocol?.Contains("stun") == true), Is.False);
        var guard = rules.Single(r => r.Rules?.Any(child => child.Protocol?.Contains("stun") == true) == true);
        Assert.That(guard.Action, Is.EqualTo(RouteRuleAction.Reject));
        var process = rules.Single(r => r.ProcessName?.Contains("Warframe.x64.exe") == true);
        Assert.That(guard.Rules!.Single(r => r.Invert == true).ProcessName, Is.EqualTo(process.ProcessName));
        Assert.That(process.Outbound, Is.EqualTo("🎮 GAMES"));
        int privateDirect = rules.FindIndex(r => r.IpIsPrivate == true);
        Assert.That(privateDirect, Is.GreaterThan(rules.IndexOf(guard)).And.LessThan(rules.IndexOf(process)));
    }

    [Test]
    public void StunOutboundUsesSourceMajorRootAndPlatformOverrides()
    {
        var profile = BoxForgeProfile.Default.ApplyOverrides(JsonNode.Parse("""
            {"privacy":{"stun_allow":{"outbound":"Direct"}},
             "platforms":{"Linux":{"privacy":{"stun_allow":{"outbound":"Route"}}}}}
            """)!.AsObject());
        Assert.That(profile.Resolve(TargetPlatform.Windows).Privacy.StunAllow.Outbound, Is.EqualTo(StunAllowOutbound.Direct));
        Assert.That(profile.Resolve(TargetPlatform.Linux).Privacy.StunAllow.Outbound, Is.EqualTo(StunAllowOutbound.Route));
        var request = JsonNode.Parse("""{"privacy":{"stun_allow":{"outbound":"Proxy"}}}""")!.AsObject();
        Assert.That(profile.Resolve(TargetPlatform.Linux, request).Privacy.StunAllow.Outbound, Is.EqualTo(StunAllowOutbound.Proxy));
    }

    [Test]
    public void WindowsStunRouteRetainsNormalFallbackWhenNoNodesExist()
    {
        var plan = ConfigurationPlanner.Plan(CreateCatalog(), BoxForgeProfile.Default.Resolve(TargetPlatform.Windows));
        var rules = SingboxRouteEmitter.Emit(plan.Route).Rules;
        Assert.That(rules.Any(r => r.Protocol?.Contains("stun") == true), Is.False);
        var game = rules.Single(r => r.ProcessName?.Contains("Warframe.x64.exe") == true);
        Assert.That(plan.Groups.Services.Single(group => group.Name == game.Outbound).Preferred, Is.EqualTo(plan.Groups.Main.Name));
        Assert.That(plan.Groups.Main.Preferred, Is.EqualTo(SingboxTags.DirectOutbound));
    }

    [Test]
    public void StunProxyWithoutNodesRejectsInsteadOfGoingDirect()
    {
        var settings = BoxForgeProfile.Default.Resolve(TargetPlatform.Windows,
            JsonNode.Parse("""{"privacy":{"stun_allow":{"outbound":"Proxy"}}}""")!.AsObject());
        var route = SingboxRouteEmitter.Emit(ConfigurationPlanner.Plan(CreateCatalog(), settings).Route);
        Assert.That(route.Rules.Single(r => r.Protocol?.Contains("stun") == true).Action,
            Is.EqualTo(RouteRuleAction.Reject));
    }

    [TestCase("""{"outbound":"Unknown"}""")]
    [TestCase("""{"proxy_group":"games"}""")]
    [TestCase("""{"proxy_group":null}""")]
    [TestCase("""{"domain":{"append":["*.example.com"]}}""")]
    [TestCase("""{"domain_suffix":{"append":[".example.com"]}}""")]
    [TestCase("""{"ip_cidr":{"append":["192.0.2.1/24"]}}""")]
    [TestCase("""{"ip_cidr":{"append":["192.0.2.0/24","192.0.2.0/24"]}}""")]
    [TestCase("""{"process_name":{"append":["game/*.exe"]}}""")]
    [TestCase("""{"process_name":{"append":["Warframe.x64.exe"]}}""")]
    public void InvalidStunAllowIsRejected(string allow)
    {
        var patch = new JsonObject { ["privacy"] = new JsonObject { ["stun_allow"] = JsonNode.Parse(allow) } };
        Assert.Throws<ProfileValidationException>(() => BoxForgeProfile.Default.Resolve(TargetPlatform.Windows, patch));
    }

    [Test]
    public void RemovingGamesServiceLeavesStunAllowIndependent()
    {
        var patch = JsonNode.Parse("""{"route":{"services":{"remove_by_key":[{"id":"games"}]}}}""")!.AsObject();
        var settings = BoxForgeProfile.Default.Resolve(TargetPlatform.Windows, patch);
        Assert.That(settings.Services.Any(service => service.Id == "games"), Is.False);
        Assert.That(settings.Privacy.StunAllow.ProcessName, Is.EqualTo(new[] { "Warframe.x64.exe" }));
    }

    [Test]
    public void TestIntervalCannotExceedIdleTimeoutDuringProfileValidation()
    {
        var patch = JsonNode.Parse("""{"tuning":{"url_test_idle_timeout":"2m"}}""")!.AsObject();
        var error = Assert.Throws<ProfileValidationException>(() => BoxForgeProfile.Default.Resolve(TargetPlatform.Android, patch))!;
        Assert.That(error.Diagnostics.Single().Path, Is.EqualTo("profile.effective.Android.tuning.url_test_interval"));
        Assert.That(error.Message, Does.Contain("url_test_interval"));
        var pair = CreateCatalog("US01", "US02");
        ConfigurationPlanner.Plan(pair, BoxForgeProfile.Default.Resolve(TargetPlatform.Linux, patch)).Validate();
        patch["tuning"]!["url_test_idle_timeout"] = "180s";
        ConfigurationPlanner.Plan(pair, BoxForgeProfile.Default.Resolve(TargetPlatform.Android, patch)).Validate();
        var plan = ConfigurationPlanner.Plan(pair, BoxForgeProfile.Default.Resolve(TargetPlatform.Android));
        var brokenPlan = plan with { Groups = plan.Groups with { Probes = [plan.Groups.Probes[0] with { IdleTimeout = "2m" }] } };
        var irError = Assert.Throws<ConfigValidationException>(() => brokenPlan.Validate())!;
        Assert.That(irError.Diagnostics.Select(d => d.Path), Does.Contain("plan.groups.probes[0].interval"));
    }

    [Test]
    public void ControlResolverCanSwitchWithoutReorderingDomesticDnsOrAddingListeners()
    {
        var settings = BoxForgeProfile.Default.Resolve(TargetPlatform.Linux, JsonNode.Parse("""
            {"features":{"api":{"enabled":true}},"dns":{"address_family":"DualStack","control_resolver":"DomesticSecondary"},"privacy":{"block_stun":false,"stun_allow":{"domain":{"append":["stun.example.org"]}}}}
            """)!.AsObject());
        var catalog = CreateCatalog("US01");
        var ipv4 = catalog.Nodes.Single() with { AddressFamily = AddressFamilyPolicy.Ipv4Only };
        var config = new SingboxConfigBuilder().Build(ConfigurationPlanner.Plan(new NodeCatalog([ipv4], catalog.Names), settings), null);
        var resolver = config.Outbounds.OfType<ProxyOutbound>().Single().DomainResolver!;
        Assert.That(resolver.Server, Is.EqualTo(SingboxTags.DirectAliDnsSecondary));
        Assert.That(resolver.Strategy, Is.EqualTo(DnsStrategy.Ipv4Only));
        Assert.That(config.Inbounds, Has.Count.EqualTo(1));
        Assert.That(config.Route.DefaultDomainResolver!.Server, Is.EqualTo(SingboxTags.DirectAliDnsSecondary));
        Assert.That(config.HttpClients.Select(c => c.DomainResolver!.Server), Is.All.EqualTo(SingboxTags.DirectAliDnsSecondary));
        Assert.That(config.Outbounds.OfType<DirectOutbound>().Single().DomainResolver!.Server, Is.EqualTo(SingboxTags.DirectAliDnsSecondary));
        Assert.That(config.Dns.Rules.First(r => r.Action == DnsRuleAction.Evaluate && r.RuleSet?.Contains("cn") == true).Server,
            Is.EqualTo(SingboxTags.DirectAliDns));
        Assert.That(config.Route.Rules.Any(r => r.Protocol?.Contains("stun") == true), Is.False);
        Assert.That(config.Route.Rules.Single(r => r.Action == RouteRuleAction.Sniff && r.Network?.Contains("udp") == true).Sniffer,
            Is.EqualTo(new[] { "quic" }));
    }

    [TestCase("198.18.0.1/30")]
    [TestCase("2001:2::1/126")]
    public void ConfigurationPlanRejectsTunAddressesOverlappingFakeIp(string address)
    {
        var profile = BoxForgeProfile.Default.Resolve(TargetPlatform.Linux,
            JsonNode.Parse("""{"dns":{"address_mode":"FakeIp","address_family":"DualStack"}}""")!.AsObject());
        var plan = ConfigurationPlanner.Plan(CreateCatalog("美国 01"), profile);
        var mutated = plan with { Tun = plan.Tun with { Addresses = [address] } };
        var error = Assert.Throws<ConfigValidationException>(() => mutated.Validate())!;
        Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Path), Does.Contain("plan.tun.addresses[0]"));
    }

    [Test]
    public void EmptySniffExclusionsKeepAnUnrestrictedTcpSniffCondition()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("""
            {"route":{"sniff":{"excluded_ports":{"replace":[]}}}}
            """));
        var profile = BoxForgeProfile.Load(source);
        var route = SingboxRouteEmitter.Emit(RouteProfileBuilder.Plan(profile.Resolve(TargetPlatform.Linux)));
        var tcpSniff = route.Rules.Single(rule => rule.Action == RouteRuleAction.Sniff && rule.Rules is not null);
        Assert.Multiple(() =>
        {
            Assert.That(tcpSniff.Rules, Has.Count.EqualTo(1));
            Assert.That(tcpSniff.Rules![0].Inbound, Is.EqualTo(new[] { SingboxTags.TunInbound }));
            Assert.That(tcpSniff.Rules[0].Network, Is.EqualTo(new[] { "tcp" }));
            Assert.That(tcpSniff.Rules[0].Invert, Is.Null);
            Assert.That(tcpSniff.Rules[0].Port, Is.Null);
        });
    }

    [Test]
    public void ProfileSectionsReachGroupsDnsRouteAndPlatformOutputs()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("""
            {
             "log":{"level":"Debug"},
             "features":{"tailscale":{"accept_routes":false,"on_demand":false},"api":{"enabled":true,"listen_port":9191}},
             "route":{"main_default_region":"jp","sniff":{"timeout":"450ms","excluded_ports":{"replace":[25,465]}}},
             "tuning":{"url_test_url":"https://probe.example.com/check","url_test_tolerance":80,"url_test_idle_timeout":"45m","url_test_interval":"2m"},
             "dns":{"timeout":"7s","cache_capacity":8192,"local_domain_suffixes":{"append":["corp.example"]}},
             "platforms":{"Linux":{"tuning":{"connect_timeout":"9s","url_test_interval":"7m"},"route":{"tun":{"addresses":{"replace":["172.20.0.1/30","fd01::1/126"]}}}}}}
            """));
        var profile = BoxForgeProfile.Load(source);
        var nodes = CreateCatalog("美国 01", "美国 02", "日本 01", "日本 02");
        var parsedNodes = NodeCatalogBuilder
            .Build(new ClashParser().Parse(ProfileConfigurationTests.Yaml("parsed"))!);
        var linux = profile.Resolve(TargetPlatform.Linux);
        var groups = ProfilePlanner.PlanGroups(nodes, linux);
        var dns = SingboxDnsEmitter.Emit(DnsProfileBuilder.Plan(linux));
        var route = SingboxRouteEmitter.Emit(RouteProfileBuilder.Plan(linux));
        var fullConfig = new SingboxConfigBuilder().Build(ConfigurationPlanner.Plan(nodes, linux), new string('a', 64));
        var tcpSniff = route.Rules.Single(rule => rule.Action == RouteRuleAction.Sniff && rule.Rules is not null);
        var tun = linux.Route.Tun;
        var api = fullConfig.Services!.OfType<ApiService>().Single();
        var tailscale = fullConfig.Endpoints!.OfType<TailscaleEndpoint>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(fullConfig.Log!.Level, Is.EqualTo("debug"));
            Assert.That(tailscale.AcceptRoutes, Is.False);
            Assert.That(tailscale.OnDemand, Is.False);
            Assert.That(api.Listen, Is.EqualTo("127.0.0.1"));
            Assert.That(api.ListenPort, Is.EqualTo(9191));
            Assert.That(api.AccessControlAllowOrigin, Is.EqualTo(new[] { "http://127.0.0.1:9191", "http://localhost:9191" }));
            Assert.DoesNotThrow(() => new BoxForge.Services.SingboxConfigValidator().Validate(fullConfig, linux.Dns.AddressFamily));
            Assert.That(groups.Main.Preferred, Is.EqualTo(RegionName("jp")));
            Assert.That(groups.Probes.Select(probe => probe.TestUrl), Is.All.EqualTo("https://probe.example.com/check"));
            Assert.That(groups.Probes.Select(probe => probe.Tolerance), Is.All.EqualTo(80));
            Assert.That(groups.Probes.Select(probe => probe.IdleTimeout), Is.All.EqualTo("45m"));
            Assert.That(groups.Probes.Select(probe => probe.Interval), Is.All.EqualTo("7m"));
            Assert.That(dns.Timeout, Is.EqualTo("7s"));
            Assert.That(dns.CacheCapacity, Is.EqualTo(8192));
            Assert.That(dns.Rules.Single(rule => rule.Server == SingboxTags.LocalDns).DomainSuffix, Does.Contain("corp.example"));
            Assert.That(route.Rules.Where(rule => rule.Action == RouteRuleAction.Sniff).Select(rule => rule.Timeout),
                Is.All.EqualTo("450ms"));
            Assert.That(tcpSniff.Rules!.Single(rule => rule.Invert == true).Port, Is.EqualTo(new[] { 25, 465 }));
            Assert.That(InboundBuilder.Emit(new TunPlan(tun.Addresses, tun.AutoRedirect, tun.MultiQueue, tun.StrictRoute)).Single().Address,
                Is.EqualTo(new[] { "172.20.0.1/30", "fd01::1/126" }));
            Assert.That(nodes.Nodes.Select(node => SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(node, linux.Tuning)).ConnectTimeout), Is.All.EqualTo("9s"));
            Assert.That(SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(parsedNodes.Nodes.Single(), linux.Tuning)).ConnectTimeout, Is.EqualTo("9s"));
        });
    }

    [Test]
    public void GroupIrKeepsPlatformPolicyAndEmitsIndependentCollections()
    {
        string[] names = ["美国 01", "美国 02", "香港 01"];
        var nodes = new NodeCatalog([], names);
        var tuning = BoxForgeProfile.Default.Resolve(TargetPlatform.Linux).Tuning;
        var plan = ProfilePlanner.PlanGroups(nodes, BoxForgeProfile.Default.Resolve(TargetPlatform.Linux));
        var first = SingboxGroupEmitter.Emit(plan);
        first.MainOutbound.Outbounds.Clear();
        first.RegionOutbounds.Single().Outbounds.Clear();
        first.RegionAutoOutbounds.Single().Outbounds.Clear();
        first.ServiceOutbounds[0].Outbounds.Clear();
        names[0] = "changed";
        var second = SingboxGroupEmitter.Emit(plan);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Leaves, Is.EqualTo(new[] { "美国 01", "美国 02", "香港 01" }));
            Assert.That(second.MainOutbound.Outbounds, Does.Contain("美国 01"));
            Assert.That(second.RegionOutbounds.Single().Outbounds, Has.Count.EqualTo(3));
            Assert.That(second.RegionAutoOutbounds.Single().Outbounds, Is.EqualTo(new[] { "美国 01", "美国 02" }));
            Assert.That(second.RegionAutoOutbounds.Single().Interval, Is.EqualTo(tuning.UrlTestInterval));
            Assert.That(second.ServiceOutbounds[0].Outbounds, Is.Not.Empty);
            Assert.That(plan.Probes.Single().Candidates, Is.EqualTo(new[] { "美国 01", "美国 02" }));
        });
    }

    [Test]
    public void GroupDiagnosticsCollectIndependentErrorsWithoutDisclosingNames()
    {
        const string hostile = "secret\nforged-path";
        var plan = ProfilePlanner.PlanGroups(CreateCatalog("美国 01", "美国 02"),
            BoxForgeProfile.Default.Resolve(TargetPlatform.Linux));
        plan = plan with { Main = plan.Main with { Preferred = "missing-preference", Candidates = [hostile] } };
        var exception = Assert.Throws<ConfigValidationException>(() => plan.Validate())!;
        Assert.Multiple(() =>
        {
            Assert.That(exception.Diagnostics.Select(item => (item.Code, item.Path)), Is.EqualTo(new[]
            {
                ("IR010", "plan.groups.main.preferred"),
                ("IR003", "plan.groups.main.candidates[0]")
            }));
            Assert.That(exception.Message, Does.Not.Contain(hostile));
        });
    }

    [TestCase("default")]
    [TestCase("target")]
    [TestCase("probe_group")]
    [TestCase("probe_single_leaf")]
    public void InvalidGroupIrFailsBeforeTargetEmission(string fault)
    {
        var plan = ProfilePlanner.PlanGroups(CreateCatalog("美国 01", "美国 02"), BoxForgeProfile.Default.Resolve(TargetPlatform.Linux));
        plan = fault switch
        {
            "default" => plan with { Main = plan.Main with { Preferred = "missing" } },
            "target" => plan with { Main = plan.Main with { Candidates = [.. plan.Main.Candidates, "missing"] } },
            "probe_group" => plan with { Probes = [plan.Probes[0] with { Candidates = [plan.Main.Name, "美国 01"] }] },
            _ => plan with { Probes = [plan.Probes[0] with { Candidates = ["美国 01"] }] }
        };
        var exception = Assert.Throws<ConfigValidationException>(() => plan.Validate())!;
        var expected = fault switch
        {
            "default" => ("IR010", "plan.groups.main.preferred"),
            "target" => ("IR003", $"plan.groups.main.candidates[{plan.Main.Candidates.Count - 1}]"),
            "probe_group" => ("IR002", "plan.groups.probes[0].candidates[0]"),
            _ => ("IR008", "plan.groups.probes[0].candidates")
        };
        Assert.That(exception.Diagnostics.Select(item => (item.Code, item.Path)), Does.Contain(expected));
    }

    [TestCase("", "SINGAPORE", true)]
    [TestCase("tr-TR", "SINGAPORE", true)]
    [TestCase("tr-TR", "sİngapore", false)]
    [TestCase("tr-TR", "sıngapore", false)]
    public void RegionPatternsPreserveCultureIndependence(string culture, string name, bool matches)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using var source = new MemoryStream(Encoding.UTF8.GetBytes(ReadDefaultProfile()));
            var profile = BuiltInProfile.Load(source);
            var definition = profile.Route.Regions.Single(region => region.Id == "sg");
            // Recreate the production pattern under this culture, regardless of static initialization order.
            var pattern = new System.Text.RegularExpressions.Regex(definition.Pattern,
                BoxForgeProfile.Default.Resolve(TargetPlatform.Linux).Regions.Single(region => region.Id == "sg").Pattern.Options);
            Assert.That(pattern.IsMatch(name), Is.EqualTo(matches));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase("root")]
    [TestCase("region")]
    [TestCase("service")]
    [TestCase("platform")]
    [TestCase("rule_set")]
    [TestCase("resolver")]
    public void BuiltInProfileRejectsUnknownKeysAtEveryLevel(string level)
    {
        var root = JsonNode.Parse(ReadDefaultProfile())!;
        JsonNode target = level switch
        {
            "region" => root["route"]!["regions"]![0]!,
            "service" => root["route"]!["services"]![0]!,
            "platform" => root["platforms"]!["Android"]!,
            "rule_set" => root["route"]!["rule_sets"]![0]!,
            "resolver" => root["dns"]!["resolvers"]!["domestic_primary"]!,
            _ => root
        };
        target["typo"] = true;
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(root.ToJsonString()));
        if (level == "platform")
        {
            var exception = Assert.Throws<ProfileValidationException>(() => new BoxForgeProfile(BuiltInProfile.Load(source)))!;
            Assert.That(exception.Diagnostics.Select(item => (item.Code, item.Path)),
                Is.EqualTo(new[] { ("PF001", "profile.platforms.Android[unknown]") }));
        }
        else
            Assert.Throws<JsonException>(() => BuiltInProfile.Load(source));
    }

    [TestCase("duplicate")]
    [TestCase("version")]
    [TestCase("missing_platform")]
    [TestCase("missing_platform_field")]
    [TestCase("unknown_enum")]
    [TestCase("numeric_enum")]
    [TestCase("null")]
    public void BuiltInProfileRejectsMalformedData(string fault)
    {
        var root = JsonNode.Parse(ReadDefaultProfile())!;
        switch (fault)
        {
            case "version": root["version"] = 1; break;
            case "missing_platform": root["platforms"]!.AsObject().Remove("Android"); break;
            case "missing_platform_field": root["dns"]!.AsObject().Remove("selection_mode"); break;
            case "unknown_enum": root["dns"]!["selection_mode"] = "Unknown"; break;
            case "numeric_enum": root["dns"]!["selection_mode"] = 123; break;
        }
        string json = fault switch
        {
            "duplicate" => ReadDefaultProfile().Replace("\"privacy\":", "\"privacy\": {}, \"privacy\":", StringComparison.Ordinal),
            "null" => "null",
            _ => root.ToJsonString()
        };
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(json));
        Assert.Throws<JsonException>(() => BuiltInProfile.Load(source));
    }

    internal static string TaiwanProfileJson()
    {
        var defaults = JsonNode.Parse(BoxForgeProfile.Default.ToResolvedJson())!;
        var route = defaults["route"]!;
        var services = route["services"]!.DeepClone().AsArray();
        var ai = services.Single(service => service!["id"]!.GetValue<string>() == "ai")!;
        ai["name"] = "AI Taiwan";
        ai["default_region"] = "tw";
        services.Add(JsonNode.Parse("""{"id":"custom","name":"Custom Games","default_region":null,"rule_sets":["games"],"precedes_domestic_routes":true}"""));
        var ruleSets = route["rule_sets"]!.DeepClone().AsArray();
        foreach (var source in ruleSets)
        {
            var tags = source!["tags"]!.AsArray();
            for (int index = tags.Count - 1; index >= 0; index--)
                if (tags[index]!.GetValue<string>() == "ai") tags.RemoveAt(index);
        }
        for (int index = ruleSets.Count - 1; index >= 0; index--)
            if (ruleSets[index]!["tags"]!.AsArray().Count == 0) ruleSets.RemoveAt(index);
        ruleSets.Add(JsonNode.Parse("""{"tags":["ai"],"url":"https://rules.example.net/ai.srs","update_interval":"12h"}"""));
        return new JsonObject
        {
            ["route"] = new JsonObject
            {
                ["regions"] = new JsonObject { ["append"] = JsonNode.Parse("""[{"id":"tw","display_name":"🇹🇼 TW","pattern":"TW[0-9]+"}]""") },
                ["services"] = new JsonObject { ["replace"] = services },
                ["rule_sets"] = new JsonObject { ["replace"] = ruleSets }
            },
            ["dns"] = new JsonObject
            {
                ["resolvers"] = new JsonObject
                {
                    ["domestic_primary"] = new JsonObject
                    {
                        ["server"] = "203.0.113.53",
                        ["server_name"] = "dns.example.net"
                    }
                }
            }
        }.ToJsonString();
    }

    private static string ReadDefaultProfile()
    {
        using Stream source = typeof(BoxForgeProfile).Assembly.GetManifestResourceStream(
            "BoxForge.Configuration.default-profile.json")!;
        using var reader = new StreamReader(source);
        return reader.ReadToEnd();
    }

    [Test]
    public void MultipleNodesCreateLeafOnlyRegionalAutoGroups()
    {
        NodeCatalog nodes = CreateCatalog(
            "美国 01",
            "美国 02",
            "日本 01",
            "日本 02",
            "香港 01",
            "香港 02",
            "新加坡 01",
            "新加坡 02",
            "ISP 01",
            "isp02",
            "其他 01");

        ProfilePlan plan = Plan(nodes, BoxForgeProfile.Default);
        HashSet<string> leafTags = nodes.Nodes
            .Select(node => node.Name)
            .ToHashSet(StringComparer.Ordinal);
        string unitedStates = RegionName("us");

        Assert.Multiple(() =>
        {
            Assert.That(plan.RegionOutbounds, Has.Count.EqualTo(5));
            Assert.That(plan.RegionAutoOutbounds, Has.Count.EqualTo(5));
            Assert.That(
                plan.RegionOutbounds.Select(outbound => outbound.Tag),
                Is.EqualTo(new[] { "🇺🇸 US", "🇯🇵 JP", "🇭🇰 HK", "🇸🇬 SG", "🏠 ISP" }));
            Assert.That(
                plan.RegionAutoOutbounds.Select(outbound => outbound.Tag),
                Is.EqualTo(new[]
                {
                    "🇺🇸 US AUTO",
                    "🇯🇵 JP AUTO",
                    "🇭🇰 HK AUTO",
                    "🇸🇬 SG AUTO",
                    "🏠 ISP AUTO"
                }));
            Assert.That(plan.MainOutbound.Default, Is.EqualTo(unitedStates));
            Assert.That(
                plan.MainOutbound.Outbounds,
                Does.Not.Contain("⚡ AUTO"));
        });

        foreach (SelectorOutbound region in plan.RegionOutbounds)
        {
            UrlTestOutbound auto = plan.RegionAutoOutbounds.Single(candidate =>
                candidate.Tag == $"{region.Tag} AUTO");
            Assert.Multiple(() =>
            {
                Assert.That(region.Default, Is.EqualTo(auto.Tag));
                Assert.That(region.Outbounds[0], Is.EqualTo(auto.Tag));
                Assert.That(region.InterruptExistConnections, Is.True);
                Assert.That(region.Outbounds.Skip(1), Is.EqualTo(auto.Outbounds));
                Assert.That(
                    auto.Outbounds,
                    Is.All.Matches<string>(leafTags.Contains));
                Assert.That(auto.Outbounds, Has.Count.GreaterThanOrEqualTo(2));
                Assert.That(auto.InterruptExistConnections, Is.False);
            });
        }

        foreach (SelectorOutbound service in plan.ServiceOutbounds)
        {
            ServiceDefinition definition = BoxForgeProfile.Default.Services.Single(
                candidate => candidate.Name == service.Tag);
            if (definition.DefaultRegion is not null)
            {
                Assert.That(
                    service.Default,
                    Is.EqualTo(RegionName(definition.DefaultRegion)));
                Assert.That(service.Default, Does.Not.EndWith(" AUTO"));
            }
        }
    }

    [Test]
    public void SingleNodeDoesNotCreateAutoGroupsAndBecomesMainDefault()
    {
        NodeCatalog nodes = CreateCatalog("美国 01");

        ProfilePlan plan = Plan(nodes, BoxForgeProfile.Default);

        Assert.Multiple(() =>
        {
            Assert.That(plan.RegionAutoOutbounds, Is.Empty);
            Assert.That(plan.RegionOutbounds, Is.Empty);
            Assert.That(plan.MainOutbound.Default, Is.EqualTo("美国 01"));
            Assert.That(
                plan.MainOutbound.Outbounds,
                Is.EqualTo(new[] { "美国 01", SingboxTags.DirectOutbound }));
        });
    }

    [Test]
    public void MultipleNodesWithoutUnitedStatesPreferTheFirstRegionGroup()
    {
        ProfilePlan plan = Plan(CreateCatalog("日本 01", "日本 02"), BoxForgeProfile.Default);
        string japan = RegionName("jp");

        Assert.Multiple(() =>
        {
            Assert.That(plan.MainOutbound.Default, Is.EqualTo(japan));
            Assert.That(plan.MainOutbound.Outbounds, Does.Contain(japan));
            Assert.That(plan.MainOutbound.Outbounds, Does.Not.Contain("⚡ AUTO"));
        });
    }

    [Test]
    public void MultipleUnmatchedNodesFallBackToTheFirstLeafNode()
    {
        ProfilePlan plan = Plan(CreateCatalog("其他 01", "其他 02"), BoxForgeProfile.Default);

        Assert.Multiple(() =>
        {
            Assert.That(plan.RegionOutbounds, Is.Empty);
            Assert.That(plan.RegionAutoOutbounds, Is.Empty);
            Assert.That(plan.MainOutbound.Default, Is.EqualTo("其他 01"));
            Assert.That(
                plan.MainOutbound.Outbounds,
                Is.EqualTo(new[]
                {
                    "其他 01",
                    "其他 02",
                    SingboxTags.DirectOutbound
                }));
        });
    }

    [Test]
    public void SinglePreferredRegionLeavesRemainServiceTargetsWithoutGeneratingGroups()
    {
        ProfilePlan plan = Plan(CreateCatalog("美国 01", "日本 01", "日本 02", "香港 01"), BoxForgeProfile.Default);
        Assert.That(plan.RegionOutbounds.Select(group => group.Tag), Is.EqualTo(new[] { "🇯🇵 JP" }));
        Assert.That(plan.MainOutbound.Default, Is.EqualTo("美国 01"));
        foreach (SelectorOutbound service in plan.ServiceOutbounds)
        {
            ServiceDefinition definition = BoxForgeProfile.Default.Services.Single(candidate => candidate.Name == service.Tag);
            string expected = definition.DefaultRegion switch
            {
                "us" => "美国 01",
                "hk" => "香港 01",
                _ => SingboxTags.MainProxyGroup
            };
            Assert.That(service.Default, Is.EqualTo(expected));
            Assert.That(service.Outbounds, Does.Contain(expected));
            Assert.That(service.Outbounds, Does.Not.Contain("🇺🇸 US").And.Not.Contain("🇭🇰 HK"));
        }
    }

    [Test]
    public void SinglePreferredMainRegionWinsOverEarlierUnmatchedAndOtherRegionNodes()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("""{"route":{"main_default_region":"hk"}}"""));
        var profile = BoxForgeProfile.Load(source);
        foreach (string[] names in new[]
                 {
                     new[] { "其他 01", "香港 01" },
                     new[] { "日本 01", "日本 02", "香港 01" }
                 })
        {
            ProfilePlan plan = Plan(CreateCatalog(names), profile);
            Assert.That(plan.MainOutbound.Default, Is.EqualTo("香港 01"));
            Assert.That(plan.MainOutbound.Outbounds, Does.Contain("香港 01"));
        }
    }

    [Test]
    public void MissingPreferredRegionsUseMainNotAnUnrelatedRegion()
    {
        ProfilePlan plan = Plan(CreateCatalog("日本 01", "日本 02"), BoxForgeProfile.Default);
        Assert.That(plan.ServiceOutbounds.Select(service => service.Default), Is.All.EqualTo(SingboxTags.MainProxyGroup));
    }

    [Test]
    public void EmptyInventoryProducesOnlyValidDirectMainAndServiceReferences()
    {
        ProfilePlan plan = Plan(CreateCatalog(), BoxForgeProfile.Default);
        Assert.That(plan.MainOutbound.Default, Is.EqualTo(SingboxTags.DirectOutbound));
        Assert.That(plan.RegionOutbounds, Is.Empty);
        Assert.That(plan.RegionAutoOutbounds, Is.Empty);
        Assert.That(plan.ServiceOutbounds.Select(service => service.Default), Is.All.EqualTo(SingboxTags.MainProxyGroup));
    }

    private static ProfilePlan Plan(NodeCatalog nodes, BoxForgeProfile profile) =>
        SingboxGroupEmitter.Emit(ProfilePlanner.PlanGroups(nodes, profile.Resolve(TargetPlatform.Linux)));

    private static NodeCatalog CreateCatalog(params string[] names)
    {
        if (names.Length == 0) return new NodeCatalog([], names);
        var source = new ClashParser().Parse(ProfileConfigurationTests.Yaml(names))!;
        return new NodeCatalog(source.Proxies.Select(ProxyNodeParser.Parse).ToArray(), names);
    }

    private static string RegionName(string regionId) =>
        BoxForgeProfile.Default.Resolve(TargetPlatform.Linux).Regions.Single(definition =>
            definition.Id == regionId).DisplayName;
}
