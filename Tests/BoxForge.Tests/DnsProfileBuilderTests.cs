using BoxForge.Exceptions;
using BoxForge.Models.Intermediate;
using BoxForge.Builders;
using BoxForge.Builders.Components;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoxForge.Configuration;
using BoxForge.Models;
using BoxForge.Models.Singbox;

namespace BoxForge.Tests;

[TestFixture]
public sealed class DnsProfileBuilderTests
{
    [TestCase("1.5s", "1.5s")]
    [TestCase("2001ms", "2s")]
    public void SequentialPrimaryTimeoutIsCappedForEveryQueryType(string timeout, string expected)
    {
        var profile = BoxForgeProfile.Default.Resolve(TargetPlatform.Android,
            new JsonObject { ["dns"] = new JsonObject { ["timeout"] = timeout, ["address_family"] = "DualStack" } });
        var dns = SingboxDnsEmitter.Emit(DnsProfileBuilder.Plan(profile));
        var evaluations = dns.Rules.Where(r => r.Action == DnsRuleAction.Evaluate).ToArray();
        Assert.That(evaluations, Is.Not.Empty);
        foreach (var rule in evaluations)
            Assert.That(rule.Timeout, Is.EqualTo(rule.Tag!.Contains("primary", StringComparison.Ordinal) ? expected : null));
    }

    [TestCase(TargetPlatform.Android, AddressFamilyPolicy.Ipv4Only)]
    [TestCase(TargetPlatform.Linux, AddressFamilyPolicy.Ipv4Only)]
    [TestCase(TargetPlatform.Windows, AddressFamilyPolicy.Ipv4Only)]
    [TestCase(TargetPlatform.Android, AddressFamilyPolicy.DualStack)]
    [TestCase(TargetPlatform.Linux, AddressFamilyPolicy.DualStack)]
    [TestCase(TargetPlatform.Windows, AddressFamilyPolicy.DualStack)]
    public void DnsPlanSnapshotsPolicyAndEmitsIndependentConfigurations(TargetPlatform platform, AddressFamilyPolicy addressFamily)
    {
        var profile = BoxForgeProfile.Default.ApplyOverrides(JsonSerializer.SerializeToNode(new
        {
            platforms = new Dictionary<string, object>
            {
                [platform.ToString()] = new { dns = new { address_family = addressFamily.ToString() } }
            }
        })!.AsObject());
        var plan = DnsProfileBuilder.Plan(profile.Resolve(platform));
        string expected = JsonSerializer.Serialize(SingboxDnsEmitter.Emit(DnsProfileBuilder.Plan(profile.Resolve(platform))));
        var first = SingboxDnsEmitter.Emit(plan);
        Assert.That(JsonSerializer.Serialize(first), Is.EqualTo(expected));
        first.Servers.Clear();
        foreach (DnsRule rule in first.Rules)
        {
            rule.RuleSet?.Clear();
            rule.QueryType?.Clear();
            rule.PreferredBy?.Clear();
            rule.IpCidr?.Clear();
            rule.DefaultInterfaceAddress?.Clear();
            foreach (DnsRule child in rule.Rules ?? [])
            {
                child.QueryType?.Clear();
                child.DefaultInterfaceAddress?.Clear();
            }
            rule.Rules?.Clear();
        }
        first.Rules.Clear();
        var changedProfile = profile.ApplyOverrides(JsonSerializer.SerializeToNode(new
        {
            features = new { tailscale = new { enabled = false } }
        })!.AsObject());
        Assert.Multiple(() =>
        {
            Assert.That(JsonSerializer.Serialize(SingboxDnsEmitter.Emit(plan)), Is.EqualTo(expected));
            Assert.That(plan.AddressFamily, Is.EqualTo(addressFamily));
            Assert.That(plan.SelectionMode, Is.EqualTo(profile.Resolve(platform).Dns.SelectionMode));
            Assert.That(plan.TailscaleEnabled, Is.True);
            Assert.That(DnsProfileBuilder.Plan(profile.Resolve(platform)).TailscaleEnabled, Is.True);
            Assert.That(DnsProfileBuilder.Plan(changedProfile.Resolve(platform)).TailscaleEnabled, Is.False);
            DnsConfig emitted = SingboxDnsEmitter.Emit(plan);
            var evaluations = ResolverBlocks(emitted.Rules).Select(block => emitted.Rules[block.Start]).ToArray();
            var scopes = ExpectedResolverScopes(profile.Resolve(platform)).ToArray();
            string suffix = "-a";
            Assert.That(evaluations.Select(rule => rule.Tag),
                Is.EqualTo(scopes.Select(scope => $"response-{scope.Name}-primary{suffix}")));
            Assert.That(evaluations[0].RuleSet, Is.EqualTo(new[] { "ai", "service-ai-domains" }));
            Assert.That(evaluations[^2].RuleSet, Is.EqualTo(new[] { RuleSetTags.Cn }));
            Assert.That(evaluations[^1].RuleSet, Is.Null);
            Assert.That(plan.Pools.Select(pool => pool.ServiceId),
                Is.EqualTo(profile.Services.Where(service => service.PrecedesDomesticRoutes)
                    .Select(service => (string?)service.Id).Append(null)
                    .Concat(profile.Services.Where(service => !service.PrecedesDomesticRoutes).Select(service => (string?)service.Id))
                    .Append(null)));
            Assert.That(emitted.Rules.Single(rule => rule.Action == DnsRuleAction.Predefined
                && rule.Rcode == DnsResponseCode.NameError && rule.RuleSet?.Contains(RuleSetTags.Ads) == true).RuleSet, Is.EqualTo(new[] { RuleSetTags.Ads }));
        });
    }

    [Test]
    public void ResponsesInheritPrecedingEvaluateScopeAcrossPolicies(
        [Values] TargetPlatform platform,
        [Values] AddressFamilyPolicy family,
        [Values] DnsResolverSelectionMode selectionMode)
    {
        var profile = BoxForgeProfile.Default.Resolve(platform, JsonSerializer.SerializeToNode(new
        {
            dns = new { address_family = family.ToString(), selection_mode = selectionMode.ToString() }
        })!.AsObject());
        DnsConfig dns = SingboxDnsEmitter.Emit(DnsProfileBuilder.Plan(profile));
        Assert.That(dns.Optimistic!.Enabled, Is.False);
        Assert.That(dns.Rules.Where(rule => rule.Action == DnsRuleAction.Evaluate)
            .All(rule => rule.DisableOptimisticCache is null), Is.True);
        var precedingEvaluations = new HashSet<string>(StringComparer.Ordinal);
        foreach (DnsRule rule in dns.Rules)
        {
            if (rule.Action == DnsRuleAction.Evaluate)
            {
                Assert.That(rule.Tag, Is.Not.Null);
                Assert.That(precedingEvaluations.Add(rule.Tag!), Is.True, "Evaluate tags must be unique.");
            }
            else if (rule.Action == DnsRuleAction.Respond)
            {
                Assert.That(rule.RuleSet, Is.Null, "Response scope must come only from match_response.");
                Assert.That(rule.MatchResponse, Is.Not.Null);
                Assert.That(precedingEvaluations, Does.Contain(rule.MatchResponse));
            }
        }

        var blocks = ResolverBlocks(dns.Rules).ToArray();
        var scopes = ExpectedResolverScopes(profile).ToArray();
        Assert.That(blocks, Has.Length.EqualTo(scopes.Length));
        for (int index = 0; index < blocks.Length; index++)
            foreach (DnsRule rule in dns.Rules.Skip(blocks[index].Start).Take(blocks[index].End - blocks[index].Start + 1)
                .Where(rule => rule.Action != DnsRuleAction.Respond))
                Assert.That(rule.RuleSet, Is.EqualTo(scopes[index].RuleSets),
                    "Evaluate and terminal SERVFAIL rules must retain their pool scope.");
    }

    [Test]
    public void Ipv6AddressRacesPreserveScopeFallbackAcrossPlatforms()
    {
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
            foreach (AddressFamilyPolicy family in new[] { AddressFamilyPolicy.DualStack })
            {
                var profile = BoxForgeProfile.Default.ApplyOverrides(JsonSerializer.SerializeToNode(new
                {
                    platforms = new Dictionary<string, object>
                    {
                        [platform.ToString()] = new { dns = new { address_family = family.ToString(), selection_mode = "ParallelFastest" } }
                    }
                })!.AsObject());
                DnsPlan plan = DnsProfileBuilder.Plan(profile.Resolve(platform));
                Assert.DoesNotThrow(plan.Validate);
                DnsConfig dns = SingboxDnsEmitter.Emit(plan);
                foreach (var definition in ExpectedResolverScopes(profile.Resolve(platform)))
                {
                    string primary = $"response-{definition.Name}-primary-aaaa";
                    string secondary = $"response-{definition.Name}-secondary-aaaa";
                    List<DnsRule> pool = GetPoolRules(dns.Rules, primary);
                    Assert.That(pool, Has.Count.EqualTo(9));
                    Assert.That(pool.All(rule => rule.QueryType?.SequenceEqual(["AAAA"]) == true), Is.True);
                    Assert.That(pool.Take(2).Select(rule => (rule.Server, rule.DisableOptimisticCache)),
                        Is.EqualTo(new[] { (definition.PrimaryResolver, (bool?)null), (definition.SecondaryResolver, (bool?)null) }));
                    Assert.That(pool.Take(2).All(rule =>
                        rule.RuleSet?.SequenceEqual(definition.RuleSets ?? []) ?? definition.RuleSets is null), Is.True);
                    Assert.That(pool.Skip(2).Take(2).Select(rule => rule.MatchResponse), Is.EqualTo(new[] { primary, secondary }));
                    Assert.That(pool.Skip(2).Take(2).All(rule => rule.Action == DnsRuleAction.Respond
                        && rule.ResponseRcode == DnsResponseCode.NoError && rule.Race == true
                        && rule.IpCidr?.SequenceEqual(["::/0"]) == true && rule.RuleSet is null), Is.True);
                    AssertResponses(pool.Skip(4).Take(4).ToList(),
                        [primary, secondary, primary, secondary],
                        [DnsResponseCode.NoError, DnsResponseCode.NoError, DnsResponseCode.NameError, DnsResponseCode.NameError],
                        [null, null, null, null]);
                    AssertTerminalServfail(pool[^1], definition.RuleSets);
                    Assert.That(dns.Rules.IndexOf(pool[^1]), Is.LessThan(dns.Rules.FindIndex(rule => rule.Tag == $"response-{definition.Name}-primary")));
                }
            }
    }

    [TestCase(TargetPlatform.Android)]
    [TestCase(TargetPlatform.Linux)]
    [TestCase(TargetPlatform.Windows)]
    public void UserQueryTimeoutCapsTheSequentialPrimaryBudget(TargetPlatform platform)
    {
        var document = BoxForgeProfile.Default.ApplyOverrides(JsonNode.Parse("""{"dns":{"timeout":"1500ms"}}""")!.AsObject());
        var plan = DnsProfileBuilder.Plan(document.Resolve(platform));
        Assert.DoesNotThrow(plan.Validate);
        var dns = SingboxDnsEmitter.Emit(plan);
        Assert.That(dns.Timeout, Is.EqualTo("1500ms"));
        foreach (var rule in dns.Rules.Where(rule => rule.Action == DnsRuleAction.Evaluate))
            Assert.That(rule.Timeout, Is.EqualTo(platform == TargetPlatform.Android && rule.Tag!.Contains("-primary", StringComparison.Ordinal)
                ? "1500ms" : null));
    }

    [Test]
    public void DnsEmissionExpandsIpv4GuardAndServiceResolverPolicy()
    {
        var plan = CreatePlan(TargetPlatform.Linux, tailscaleEnabled: true, AddressFamilyPolicy.Ipv4Only);
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        var guard = dns.Rules[0];
        var tailscale = dns.Rules[1];
        var blocking = dns.Rules[2];
        var firstService = BoxForgeProfile.Default.Services
            .OrderByDescending(service => service.PrecedesDomesticRoutes).First();
        string resolverTag = $"dns-service-{firstService.Id}-cloudflare";
        var serviceEvaluation = dns.Rules.First(rule => rule.Action == DnsRuleAction.Evaluate);
        Assert.Multiple(() =>
        {
            Assert.That(guard.QueryType, Is.EqualTo(new[] { "AAAA" }));
            Assert.That(guard.Rules, Is.Null);
            Assert.That(guard.Action, Is.EqualTo(DnsRuleAction.Predefined));
            Assert.That(guard.Rcode, Is.EqualTo(DnsResponseCode.NoError));
            Assert.That(tailscale.Server, Is.EqualTo(SingboxTags.TailscaleDns));
            Assert.That(tailscale.DisableOptimisticCache, Is.True);
            Assert.That(blocking.RuleSet, Is.EqualTo(new[] { RuleSetTags.Ads }));
            Assert.That(blocking.Rcode, Is.EqualTo(DnsResponseCode.NameError));
            Assert.That(serviceEvaluation.Action, Is.EqualTo(DnsRuleAction.Evaluate));
            Assert.That(serviceEvaluation.RuleSet, Is.EqualTo(new[] { "ai", "service-ai-domains" }));
            Assert.That(serviceEvaluation.Server, Is.EqualTo(resolverTag));
            Assert.That(serviceEvaluation.QueryType, Is.EqualTo(new[] { "A" }));
            Assert.That(plan.Resolvers.Single(resolver => resolver.Name == resolverTag).Detour,
                Is.EqualTo(firstService.Name));
        });
    }

    [TestCase(AddressFamilyPolicy.Ipv4Only)]
    [TestCase(AddressFamilyPolicy.DualStack)]
    public void FakeIpModeEmitsServerAndScopedRulesWithoutReplacingDomesticResolution(AddressFamilyPolicy family)
    {
        var profile = BoxForgeProfile.Default.Resolve(TargetPlatform.Linux, JsonSerializer.SerializeToNode(new
        {
            features = new { tailscale = new { enabled = false } },
            dns = new { address_family = family.ToString(), address_mode = "FakeIp" }
        })!.AsObject());
        DnsPlan plan = DnsProfileBuilder.Plan(profile);
        Assert.DoesNotThrow(plan.Validate);
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        FakeIpDnsServer fakeIp = dns.Servers.OfType<FakeIpDnsServer>().Single();
        DnsRule[] fakeIpRules = dns.Rules
            .Where(rule => rule.Action == DnsRuleAction.Route && rule.Server == SingboxTags.FakeIpDns)
            .ToArray();
        int domesticStart = dns.Rules.FindIndex(rule => rule.Action == DnsRuleAction.Evaluate
            && rule.RuleSet?.SequenceEqual([RuleSetTags.Cn]) == true);
        int servicePoolCount = plan.Pools.Count(pool => pool.Kind == DnsPoolKind.Service);

        Assert.Multiple(() =>
        {
            Assert.That(fakeIp.Tag, Is.EqualTo(SingboxTags.FakeIpDns));
            Assert.That(fakeIp.Inet4Range, Is.EqualTo("198.18.0.0/15"));
            Assert.That(fakeIp.Inet6Range, Is.EqualTo(family == AddressFamilyPolicy.DualStack ? "2001:2::/48" : null));
            Assert.That(dns.Servers[plan.Resolvers.Count + 1], Is.SameAs(fakeIp));
            Assert.That(dns.Rules[0].QueryType,
                family == AddressFamilyPolicy.Ipv4Only ? Is.EqualTo(new[] { "AAAA" }) : Is.Null);
            Assert.That(fakeIpRules, Has.Length.EqualTo(plan.Pools.Count(pool => pool.Kind != DnsPoolKind.Domestic)));
            Assert.That(fakeIpRules.Count(rule => rule.Rules?.Any(child => child.RuleSet is not null) == true),
                Is.EqualTo(servicePoolCount));
            DnsRule globalFakeIpRule = fakeIpRules.Single(rule => rule.Type is null);
            Assert.That(globalFakeIpRule.QueryType,
                Is.EqualTo(family == AddressFamilyPolicy.Ipv4Only ? new[] { "A" } : new[] { "A", "AAAA" }));
            Assert.That(fakeIpRules.SelectMany(rule => rule.Rules ?? []).Any(child => child.Invert == true), Is.False,
                "Local exceptions are handled before pools and need no per-pool exclusion.");
            Assert.That(dns.Rules.Where(rule => rule.Action == DnsRuleAction.Evaluate && rule.QueryType is not null)
                .All(rule => rule.RuleSet?.SequenceEqual([RuleSetTags.Cn]) == true), Is.True,
                "Without nonlocal exceptions only the domestic pool needs real address queries.");
            Assert.That(domesticStart, Is.GreaterThan(0));
        });
    }

    [Test]
    public void FakeIpRulesFollowServicePriorityAndKeepExceptionsInsideTheirPool()
    {
        var profile = BoxForgeProfile.Default.Resolve(TargetPlatform.Linux, JsonSerializer.SerializeToNode(new
        {
            dns = new
            {
                address_mode = "FakeIp",
                fakeip = new
                {
                    realip_domains = new { replace = new[] { "Example.COM" } },
                    realip_domain_suffixes = new { replace = new[] { "Internal.Example" } }
                }
            },
            route = new
            {
                services = new
                {
                    patch = new[] { new { id = "games", precedes_domestic_routes = false } }
                }
            }
        })!.AsObject());
        DnsPlan plan = DnsProfileBuilder.Plan(profile);
        Assert.DoesNotThrow(plan.Validate);
        Assert.That(plan.FakeIp!.RealIpDomains, Is.EqualTo(new[] { "example.com" }));
        Assert.That(plan.FakeIp.RealIpDomainSuffixes, Is.EqualTo(new[] { "internal.example" }));

        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        List<DnsRule> fakeIpRules = dns.Rules
            .Where(rule => rule.Action == DnsRuleAction.Route && rule.Server == SingboxTags.FakeIpDns)
            .ToList();
        Assert.That(fakeIpRules, Has.Count.EqualTo(plan.Pools.Count(pool => pool.Kind != DnsPoolKind.Domestic)));
        foreach (DnsRule rule in fakeIpRules)
        {
            DnsRule exception = rule.Rules![^1];
            Assert.Multiple(() =>
            {
                Assert.That(exception.Invert, Is.True);
                Assert.That(exception.Domain, Is.EqualTo(new[] { "example.com" }));
                Assert.That(exception.DomainSuffix, Is.EqualTo(new[] { "internal.example" }));
            });
        }

        int priorityStart = fakeIpRules.FindIndex(rule =>
            rule.Rules!.Any(child => child.RuleSet?.Contains("ai") == true));
        int gamesStart = fakeIpRules.FindIndex(rule =>
            rule.Rules!.Any(child => child.RuleSet?.Contains("games") == true));
        int domesticStart = dns.Rules.FindIndex(rule => rule.Action == DnsRuleAction.Evaluate
            && rule.RuleSet?.SequenceEqual([RuleSetTags.Cn]) == true);
        Assert.Multiple(() =>
        {
            Assert.That(priorityStart, Is.GreaterThanOrEqualTo(0).And.LessThan(gamesStart));
            Assert.That(dns.Rules.IndexOf(fakeIpRules[priorityStart]), Is.LessThan(domesticStart));
            Assert.That(dns.Rules.IndexOf(fakeIpRules[gamesStart]), Is.GreaterThan(domesticStart));
            Assert.That(dns.Rules[domesticStart - 1].Server, Is.Not.EqualTo(SingboxTags.FakeIpDns));
            Assert.That(fakeIpRules.SelectMany(rule => rule.Rules!.SelectMany(child => child.RuleSet ?? []))
                .Contains(RuleSetTags.Cn), Is.False);
        });
    }

    [Test]
    public void FakeIpPlanDiagnosticsRejectInconsistentModesRangesAndExceptions()
    {
        DnsPlan real = CreatePlan(TargetPlatform.Linux);
        var withPlan = real with
        {
            FakeIp = new FakeIpPlan("198.18.0.0/15", "2001:2::/48", [], [])
        };
        var error = Assert.Throws<ConfigValidationException>(() => withPlan.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)),
            Is.EqualTo(new[] { ("IR008", "plan.dns.fakeip") }));

        DnsPlan fake = real with { AddressMode = DnsAddressMode.FakeIp };
        error = Assert.Throws<ConfigValidationException>(() => fake.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)),
            Is.EqualTo(new[] { ("IR008", "plan.dns.fakeip") }));

        foreach (string address in new[] { "198.18.0.2", "2001:2::2" })
        {
            var overlap = fake with
            {
                AddressFamily = AddressFamilyPolicy.DualStack,
                FakeIp = new FakeIpPlan("198.18.0.0/15", "2001:2::/48", [], []),
                Resolvers = [real.Resolvers[0] with { Address = address }, ..real.Resolvers.Skip(1)]
            };
            error = Assert.Throws<ConfigValidationException>(() => overlap.Validate())!;
            Assert.That(error.Diagnostics.Select(item => item.Path), Does.Contain("plan.dns.resolvers[0].address"));
        }

        DnsPlan invalidRanges = fake with
        {
            FakeIp = new FakeIpPlan("198.18.1.0/15", null, ["not a domain"], ["internal.example"])
        };
        error = Assert.Throws<ConfigValidationException>(() => invalidRanges.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)), Is.EqualTo(new[]
        {
            ("IR008", "plan.dns.fakeip.inet4_range"),
            ("IR008", "plan.dns.fakeip.realip_domains[0]")
        }));

        DnsPlan dualStack = real with
        {
            AddressFamily = AddressFamilyPolicy.DualStack,
            AddressMode = DnsAddressMode.FakeIp,
            FakeIp = new FakeIpPlan("198.18.0.0/15", null, [], [])
        };
        error = Assert.Throws<ConfigValidationException>(() => dualStack.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)),
            Is.EqualTo(new[] { ("IR008", "plan.dns.fakeip.inet6_range") }));

        DnsPlan undersized = dualStack with
        {
            FakeIp = new FakeIpPlan("198.18.0.0/22", "2001:2::/118", [], [])
        };
        error = Assert.Throws<ConfigValidationException>(() => undersized.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)), Is.EqualTo(new[]
        {
            ("IR008", "plan.dns.fakeip.inet4_range"),
            ("IR008", "plan.dns.fakeip.inet6_range")
        }));

        DnsPlan nonReserved = dualStack with
        {
            FakeIp = new FakeIpPlan("203.0.0.0/16", "2001:3::/48", [], [])
        };
        error = Assert.Throws<ConfigValidationException>(() => nonReserved.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)), Is.EqualTo(new[]
        {
            ("IR008", "plan.dns.fakeip.inet4_range"),
            ("IR008", "plan.dns.fakeip.inet6_range")
        }));

        DnsPlan ula = dualStack with
        {
            FakeIp = new FakeIpPlan("198.18.0.0/15", "fd00:1234::/64", [], [])
        };
        error = Assert.Throws<ConfigValidationException>(() => ula.Validate())!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)),
            Is.EqualTo(new[] { ("IR008", "plan.dns.fakeip.inet6_range") }));
    }

    [Test]
    public void DnsDiagnosticsCollectPoolDependenciesInStableOrderWithoutDisclosingValues()
    {
        const string hostile = "secret\nforged-path";
        var plan = CreatePlan(TargetPlatform.Linux);
        plan = plan with
        {
            Pools = plan.Pools
                .SetItem(0, plan.Pools[0] with { PrimaryServer = hostile, SecondaryServer = "missing" })
                .SetItem(1, plan.Pools[1] with { PrimaryServer = hostile })
        };
        var exception = Assert.Throws<ConfigValidationException>(() => plan.Validate())!;
        Assert.Multiple(() =>
        {
            Assert.That(exception.Diagnostics.Select(item => (item.Code, item.Path)), Is.EqualTo(new[]
            {
                ("IR006", "plan.dns.pools[0].primary_server"),
                ("IR006", "plan.dns.pools[0].secondary_server"),
                ("IR006", "plan.dns.pools[1].primary_server")
            }));
            Assert.That(exception.Message, Does.Not.Contain(hostile));
        });
    }

    [Test]
    public void DefaultDnsPoolsProduceAContractDiagnostic()
    {
        var plan = CreatePlan(TargetPlatform.Linux) with { Pools = default };
        var exception = Assert.Throws<ConfigValidationException>(() => plan.Validate())!;
        Assert.That(exception.Diagnostics.Select(item => (item.Code, item.Path)),
            Is.EqualTo(new[] { ("IR008", "plan.dns.pools") }));
    }

    [TestCase(0)]
    [TestCase(2)]
    public void StandaloneDnsPlanAllowsDomesticBeforeOrBetweenServices(int domesticIndex)
    {
        var plan = CreatePlan(TargetPlatform.Linux);
        var domestic = plan.Pools.Single(pool => pool.Kind == DnsPoolKind.Domestic);
        plan = plan with { Pools = plan.Pools.Remove(domestic).Insert(domesticIndex, domestic) };

        Assert.DoesNotThrow(plan.Validate);
        Assert.That(plan.Pools.Count(pool => pool.Kind == DnsPoolKind.Domestic), Is.EqualTo(1));
        Assert.That(plan.Pools[^1].Kind, Is.EqualTo(DnsPoolKind.Global));
    }

    [TestCase("final")]
    [TestCase("primary_resolver")]
    [TestCase("secondary_resolver")]
    [TestCase("same_resolvers")]
    [TestCase("duplicate_resolver")]
    [TestCase("duplicate_service")]
    [TestCase("missing_service_id")]
    [TestCase("early_global")]
    [TestCase("no_global")]
    [TestCase("no_domestic")]
    [TestCase("duplicate_domestic")]
    [TestCase("empty_scope")]
    [TestCase("default_service_scope")]
    [TestCase("global_scope")]
    [TestCase("domestic_scope")]
    [TestCase("unknown_kind")]
    [TestCase("unknown_mode")]
    [TestCase("unknown_family")]
    [TestCase("no_pools")]
    public void InvalidDnsPlanFailsBeforeEmittingRules(string fault)
    {
        var plan = CreatePlan(TargetPlatform.Linux);
        int domestic = plan.Pools.Length - 2;
        int global = plan.Pools.Length - 1;
        plan = fault switch
        {
            "final" => plan with { FinalResolver = "missing" },
            "primary_resolver" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { PrimaryServer = "missing" }) },
            "secondary_resolver" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { SecondaryServer = "missing" }) },
            "same_resolvers" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { SecondaryServer = plan.Pools[0].PrimaryServer }) },
            "duplicate_resolver" => plan with { Resolvers = [.. plan.Resolvers, plan.Resolvers[0]] },
            "duplicate_service" => plan with { Pools = plan.Pools.SetItem(1, plan.Pools[1] with { ServiceId = plan.Pools[0].ServiceId }) },
            "missing_service_id" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { ServiceId = null }) },
            "early_global" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[global]) },
            "no_global" => plan with { Pools = plan.Pools.RemoveAt(global) },
            "no_domestic" => plan with { Pools = plan.Pools.RemoveAt(domestic) },
            "duplicate_domestic" => plan with { Pools = plan.Pools.Insert(0, plan.Pools[domestic]) },
            "empty_scope" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { RuleSets = [] }) },
            "default_service_scope" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { RuleSets = default }) },
            "global_scope" => plan with { Pools = plan.Pools.SetItem(global, plan.Pools[global] with { RuleSets = [RuleSetTags.Cn] }) },
            "domestic_scope" => plan with { Pools = plan.Pools.SetItem(domestic, plan.Pools[domestic] with { RuleSets = [RuleSetTags.Ads] }) },
            "unknown_kind" => plan with { Pools = plan.Pools.SetItem(0, plan.Pools[0] with { Kind = (DnsPoolKind)999 }) },
            "unknown_family" => plan with { AddressFamily = (AddressFamilyPolicy)999 },
            "no_pools" => plan with { Pools = [] },
            _ => plan with { SelectionMode = (DnsResolverSelectionMode)999 }
        };
        var exception = Assert.Throws<ConfigValidationException>(() => plan.Validate())!;
        var expected = fault switch
        {
            "final" => ("IR006", "plan.dns.final_resolver"),
            "primary_resolver" => ("IR006", "plan.dns.pools[0].primary_server"),
            "secondary_resolver" => ("IR006", "plan.dns.pools[0].secondary_server"),
            "same_resolvers" or "early_global" or "empty_scope" or "default_service_scope" => ("IR011", "plan.dns.pools[0]"),
            "duplicate_resolver" => ("IR009", $"plan.dns.resolvers[{plan.Resolvers.Count - 1}].name"),
            "duplicate_service" => ("IR009", "plan.dns.pools[1].service_id"),
            "missing_service_id" => ("IR009", "plan.dns.pools[0].service_id"),
            "no_global" => ("IR011", $"plan.dns.pools[{global - 1}]"),
            "no_domestic" or "duplicate_domestic" => ("IR011", "plan.dns.pools"),
            "global_scope" => ("IR011", $"plan.dns.pools[{global}]"),
            "domestic_scope" => ("IR011", $"plan.dns.pools[{domestic}]"),
            "unknown_kind" => ("IR008", "plan.dns.pools[0].kind"),
            "unknown_family" => ("IR008", "plan.dns.address_family"),
            "no_pools" => ("IR008", "plan.dns.pools"),
            _ => ("IR008", "plan.dns.selection_mode")
        };
        Assert.That(exception.Diagnostics.Select(item => (item.Code, item.Path)), Does.Contain(expected));
    }

    [TestCase(TargetPlatform.Android, DnsResolverSelectionMode.SequentialFallback)]
    [TestCase(TargetPlatform.Linux, DnsResolverSelectionMode.ParallelFastest)]
    [TestCase(TargetPlatform.Windows, DnsResolverSelectionMode.ParallelFastest)]
    public void ResolverSelectionPolicyMapsPlatforms(
        TargetPlatform platform,
        DnsResolverSelectionMode expected)
    {
        Assert.That(BoxForgeProfile.Default.Resolve(platform).Dns.SelectionMode, Is.EqualTo(expected));
    }

    [TestCase(TargetPlatform.Android, AddressFamilyPolicy.Ipv4Only, DnsStrategy.Ipv4Only, true)]
    [TestCase(TargetPlatform.Linux, AddressFamilyPolicy.Ipv4Only, DnsStrategy.Ipv4Only, true)]
    [TestCase(TargetPlatform.Windows, AddressFamilyPolicy.Ipv4Only, DnsStrategy.Ipv4Only, true)]
    [TestCase(TargetPlatform.Android, AddressFamilyPolicy.DualStack, null, false)]
    [TestCase(TargetPlatform.Linux, AddressFamilyPolicy.DualStack, null, false)]
    [TestCase(TargetPlatform.Windows, AddressFamilyPolicy.DualStack, null, false)]
    public void AddressFamilyPolicyControlsAaaaBlocking(
        TargetPlatform platform,
        AddressFamilyPolicy addressFamily,
        DnsStrategy? strategy,
        bool blocksAaaa)
    {
        var profile = BoxForgeProfile.Default.ApplyOverrides(JsonSerializer.SerializeToNode(new
        {
            dns = new { address_family = addressFamily.ToString() }
        })!.AsObject());
        DnsConfig dns = SingboxDnsEmitter.Emit(DnsProfileBuilder.Plan(profile.Resolve(platform)));
        int aaaaIndex = dns.Rules.FindIndex(rule =>
            rule.QueryType?.Contains("AAAA") == true
            && rule.Action == DnsRuleAction.Predefined && rule.Rcode == DnsResponseCode.NoError);

        Assert.Multiple(() =>
        {
            Assert.That(dns.Strategy, Is.EqualTo(strategy));
            Assert.That(aaaaIndex >= 0, Is.EqualTo(blocksAaaa));
            if (blocksAaaa)
            {
                int adsIndex = FindRuleSetIndex(dns.Rules, RuleSetTags.Ads);
                int firstPoolIndex = dns.Rules.FindIndex(rule =>
                    rule.Tag == "response-service-ai-primary");
                Assert.That(aaaaIndex, Is.LessThan(adsIndex));
                Assert.That(aaaaIndex, Is.LessThan(firstPoolIndex));
                Assert.That(dns.Rules[aaaaIndex].Rcode, Is.EqualTo(DnsResponseCode.NoError));
            }
        });
    }


    [Test]
    public void TailscaleRoutePrecedesAdBlockingAndAdRuleReturnsNxDomain()
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(TargetPlatform.Linux, tailscaleEnabled: true));
        int tailscaleIndex = dns.Rules.FindIndex(rule =>
            rule.PreferredBy?.Contains(SingboxTags.TailscaleDns) == true);
        int adsIndex = FindRuleSetIndex(dns.Rules, RuleSetTags.Ads);
        DnsRule adsRule = dns.Rules[adsIndex];

        Assert.Multiple(() =>
        {
            Assert.That(tailscaleIndex, Is.GreaterThanOrEqualTo(0));
            Assert.That(tailscaleIndex, Is.LessThan(adsIndex));
            Assert.That(adsRule.Action, Is.EqualTo(DnsRuleAction.Predefined));
            Assert.That(adsRule.Rcode, Is.EqualTo(DnsResponseCode.NameError));
        });
    }

    [Test]
    public void TailscaleDnsOrderFollowsIpv4OnlyGuard(
        [Values(TargetPlatform.Android, TargetPlatform.Linux, TargetPlatform.Windows)] TargetPlatform platform,
        [Values(AddressFamilyPolicy.Ipv4Only, AddressFamilyPolicy.DualStack)] AddressFamilyPolicy addressFamily)
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(platform, tailscaleEnabled: true, addressFamily));
        int tailscaleIndex = dns.Rules.FindIndex(rule => rule.Server == SingboxTags.TailscaleDns);
        int guardIndex = dns.Rules.FindIndex(rule => rule.Action == DnsRuleAction.Predefined
            && rule.Rcode == DnsResponseCode.NoError);
        Assert.Multiple(() =>
        {
            Assert.That(tailscaleIndex, Is.EqualTo(addressFamily == AddressFamilyPolicy.Ipv4Only ? 1 : 0));
            Assert.That(guardIndex, Is.EqualTo(addressFamily == AddressFamilyPolicy.Ipv4Only ? 0 : -1));
            Assert.That(dns.Rules[tailscaleIndex].Action, Is.EqualTo(DnsRuleAction.Route));
            Assert.That(dns.Rules[tailscaleIndex].PreferredBy, Is.EqualTo(new[] { SingboxTags.TailscaleDns }));
            Assert.That(dns.Rules[tailscaleIndex].QueryType, Is.Null, "MagicDNS must accept AAAA as well as A queries.");
            Assert.That(dns.Rules[tailscaleIndex].DisableOptimisticCache, Is.True);
        });
    }

    [TestCase(TargetPlatform.Android)]
    [TestCase(TargetPlatform.Linux)]
    [TestCase(TargetPlatform.Windows)]
    public void ServiceDnsClassificationMatchesRoutesBeforeDomesticPool(TargetPlatform platform)
    {
        var profile = BoxForgeProfile.Default;
        var plan = CreatePlan(platform);
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        RouteConfig route = SingboxRouteEmitter.Emit(RouteProfileBuilder.Plan(profile.Resolve(platform)));
        int adsIndex = FindRuleSetIndex(dns.Rules, RuleSetTags.Ads);
        int domesticIndex = dns.Rules.FindIndex(rule => rule.Tag == DnsResponseTags.DomesticPrimary);

        Assert.Multiple(() =>
        {
            Assert.That(profile.Services.All(service => service.PrecedesDomesticRoutes), Is.True,
                "All built-in services, including Spotify and Games, precede domestic routing and DNS.");
            foreach (var service in profile.Services)
            {
                var primary = dns.Rules.Single(rule => rule.Tag == $"response-service-{service.Id}-primary");
                var secondary = dns.Rules.Single(rule => rule.Tag == $"response-service-{service.Id}-secondary");
                Assert.That(primary.Server, Is.EqualTo(SingboxTags.ServiceDns(service.Id, "cloudflare")));
                Assert.That(secondary.Server, Is.EqualTo(SingboxTags.ServiceDns(service.Id, "google")));
                var serviceRoute = route.Rules.Single(rule => rule.Action == RouteRuleAction.Route
                    && rule.RuleSet?.SequenceEqual(ExpectedServiceTags(service)) == true);
                Assert.That(primary.RuleSet, Is.EqualTo(ExpectedServiceTags(service)));
                Assert.That(secondary.RuleSet, Is.EqualTo(ExpectedServiceTags(service)));
                Assert.That(dns.Rules.IndexOf(primary), Is.GreaterThan(adsIndex).And.LessThan(domesticIndex));
                Assert.That(plan.Resolvers.Single(resolver => resolver.Name == primary.Server).Detour,
                    Is.EqualTo(serviceRoute.Outbound).And.EqualTo(service.Name));
                Assert.That(plan.Resolvers.Single(resolver => resolver.Name == secondary.Server).Detour,
                    Is.EqualTo(serviceRoute.Outbound));
            }
        });
    }

    [Test]
    public void OverlappingServicePoolsFollowServicePriorityAndListOrderWithCustomIdentities()
    {
        var profile = BoxForgeProfile.Default.ApplyOverrides(JsonNode.Parse("""
            {"route":{"services":{"replace":[
              {"id":"late","name":"Late service","default_region":"hk","rule_sets":["ai"],"precedes_domestic_routes":false},
              {"id":"first","name":"First service","default_region":"jp","rule_sets":["ai"],"precedes_domestic_routes":true},
              {"id":"second","name":"Second service","default_region":"us","rule_sets":["ai"],"precedes_domestic_routes":true}
            ]}}}
            """)!.AsObject());
        var plan = DnsProfileBuilder.Plan(profile.Resolve(TargetPlatform.Linux));
        var dns = SingboxDnsEmitter.Emit(plan);
        var route = SingboxRouteEmitter.Emit(RouteProfileBuilder.Plan(profile.Resolve(TargetPlatform.Linux)));
        var serviceRoutes = route.Rules.Where(rule => rule.RuleSet?.SequenceEqual(["ai"]) == true
            && rule.Action == RouteRuleAction.Route).ToArray();

        Assert.Multiple(() =>
        {
            Assert.DoesNotThrow(plan.Validate);
            Assert.That(plan.Pools.Select(pool => (pool.Kind, pool.ServiceId)), Is.EqualTo(new[]
            {
                (DnsPoolKind.Service, (string?)"first"), (DnsPoolKind.Service, "second"),
                (DnsPoolKind.Domestic, null), (DnsPoolKind.Service, "late"), (DnsPoolKind.Global, null)
            }));
            Assert.That(ResolverBlocks(dns.Rules).Select(block => dns.Rules[block.Start].Tag),
                Is.EqualTo(new[] { "response-service-first-primary-a", "response-service-second-primary-a",
                    "response-domestic-primary-a", "response-service-late-primary-a", "response-global-primary-a" }));
            Assert.That(serviceRoutes.Select(rule => rule.Outbound),
                Is.EqualTo(new[] { "First service", "Second service", "Late service" }));
            var domesticRoutes = route.Rules.Where(rule => rule.Outbound == SingboxTags.DirectOutbound
                && rule.RuleSet?.Any(scope => scope is RuleSetTags.Cn or RuleSetTags.CnIp) == true).ToArray();
            Assert.That(domesticRoutes, Has.Length.EqualTo(2));
            foreach (var domesticRoute in domesticRoutes)
            {
                Assert.That(domesticRoute.Port, Is.Null);
                Assert.That(domesticRoute.Network, Is.Null);
                Assert.That(route.Rules.IndexOf(domesticRoute), Is.GreaterThan(route.Rules.IndexOf(serviceRoutes[1]))
                    .And.LessThan(route.Rules.IndexOf(serviceRoutes[2])));
            }
            for (int index = 0; index < serviceRoutes.Length; index++)
            {
                string id = new[] { "first", "second", "late" }[index];
                Assert.That(plan.Resolvers.Single(resolver => resolver.Name == SingboxTags.ServiceDns(id, "cloudflare")).Detour,
                    Is.EqualTo(serviceRoutes[index].Outbound));
                Assert.That(dns.Rules.Single(rule => rule.Tag == $"response-service-{id}-primary").RuleSet,
                    Is.EqualTo(new[] { "ai" }));
            }
            Assert.That(plan.Resolvers.Single(resolver => resolver.Name == "dns-service-first-cloudflare").Detour,
                Is.EqualTo("First service"));
        });
    }

    [Test]
    public void ServiceDnsUsesPlatformAndRequestNamesAndResolverOverridesWithoutLeaking()
    {
        var profile = BoxForgeProfile.Default.ApplyOverrides(JsonNode.Parse("""
            {"platforms":{"Linux":{"route":{"services":{"patch":[{"id":"ai","name":"Linux AI"}]}}}}}
            """)!.AsObject());
        var request = JsonNode.Parse("""
            {"route":{"services":{"patch":[{"id":"ai","name":"Request AI"}]}},
             "dns":{"resolvers":{"proxy_primary":{"server":"1.0.0.1"}}}}
            """)!.AsObject();
        var effective = profile.Resolve(TargetPlatform.Linux, request);
        var plan = DnsProfileBuilder.Plan(effective);
        var resolver = plan.Resolvers.Single(resolver => resolver.Name == "dns-service-ai-cloudflare");
        var route = SingboxRouteEmitter.Emit(RouteProfileBuilder.Plan(effective));

        Assert.Multiple(() =>
        {
            Assert.That(resolver.Detour, Is.EqualTo("Request AI"));
            Assert.That(resolver.Address, Is.EqualTo("1.0.0.1"));
            Assert.That(route.Rules.Single(rule => rule.Action == RouteRuleAction.Route
                && rule.RuleSet?.SequenceEqual(["ai", "service-ai-domains"]) == true).Outbound, Is.EqualTo(resolver.Detour));
            Assert.That(DnsProfileBuilder.Plan(profile.Resolve(TargetPlatform.Linux)).Resolvers.Single(resolver => resolver.Name == "dns-service-ai-cloudflare").Detour,
                Is.EqualTo("Linux AI"));
            Assert.That(DnsProfileBuilder.Plan(profile.Resolve(TargetPlatform.Windows)).Resolvers.Single(resolver => resolver.Name == "dns-service-ai-cloudflare").Detour,
                Is.EqualTo(BoxForgeProfile.Default.Services.Single(service => service.Id == "ai").Name));
        });
    }

    [Test]
    public void AndroidPoolsQuerySecondaryOnlyAfterPrimaryIsUnacceptable()
    {
        var plan = CreatePlan(TargetPlatform.Android);
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        foreach (var pool in ExpectedResolverScopes(BoxForgeProfile.Default.Resolve(TargetPlatform.Android)))
        {
            AssertSequentialFallbackPool(dns.Rules,
                $"response-{pool.Name}-primary", $"response-{pool.Name}-secondary",
                pool.RuleSets, pool.PrimaryResolver, pool.SecondaryResolver);
        }
    }

    [TestCase(TargetPlatform.Linux)]
    [TestCase(TargetPlatform.Windows)]
    public void DesktopPoolsRaceOnlyNoErrorAndPreferPrimaryNxDomain(
        TargetPlatform platform)
    {
        var plan = CreatePlan(platform);
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        foreach (var pool in ExpectedResolverScopes(BoxForgeProfile.Default.Resolve(platform)))
        {
            AssertParallelFastestPool(dns.Rules,
                $"response-{pool.Name}-primary", $"response-{pool.Name}-secondary",
                pool.RuleSets, pool.PrimaryResolver, pool.SecondaryResolver);
        }
    }

    [Test]
    public void DesktopServiceRuleShapeEncodesPositiveRaceAndOrderedNxDomain()
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(TargetPlatform.Linux));
        List<DnsRule> pool = GetPoolRules(
            dns.Rules,
            "response-service-ai-primary");

        List<DnsRule> bothPositive = MatchingResponses(
            pool, DnsResponseCode.NoError, DnsResponseCode.NoError);
        List<DnsRule> primaryNxSecondaryPositive = MatchingResponses(
            pool, DnsResponseCode.NameError, DnsResponseCode.NoError);
        List<DnsRule> bothNx = MatchingResponses(
            pool, DnsResponseCode.NameError, DnsResponseCode.NameError);
        List<DnsRule> primaryFailureSecondaryPositive = MatchingResponses(
            pool, null, DnsResponseCode.NoError);
        List<DnsRule> bothFailure = MatchingResponses(pool, null, null);

        Assert.Multiple(() =>
        {
            Assert.That(bothPositive.Select(rule => rule.MatchResponse),
                Is.EqualTo(new[]
                {
                    "response-service-ai-primary",
                    "response-service-ai-secondary"
                }));
            Assert.That(bothPositive.All(rule => rule.Race == true), Is.True);
            Assert.That(primaryNxSecondaryPositive.Select(rule =>
                    (rule.MatchResponse, rule.ResponseRcode, rule.Race)),
                Is.EqualTo(new[]
                {
                    ("response-service-ai-secondary",
                        (DnsResponseCode?)DnsResponseCode.NoError, (bool?)true),
                    ("response-service-ai-primary",
                        (DnsResponseCode?)DnsResponseCode.NameError, (bool?)null)
                }));
            Assert.That(bothNx.Select(rule => rule.MatchResponse),
                Is.EqualTo(new[]
                {
                    "response-service-ai-primary",
                    "response-service-ai-secondary"
                }));
            Assert.That(bothNx.All(rule => rule.Race is null), Is.True);
            Assert.That(primaryFailureSecondaryPositive.Single().MatchResponse,
                Is.EqualTo("response-service-ai-secondary"));
            Assert.That(primaryFailureSecondaryPositive.Single().Race, Is.True);
            Assert.That(bothFailure, Is.Empty);
            Assert.That(pool[^1].Action, Is.EqualTo(DnsRuleAction.Predefined));
            Assert.That(pool[^1].Rcode, Is.EqualTo(DnsResponseCode.ServerFailure));
        });
    }

    [TestCase(TargetPlatform.Linux, "response-service-ai-primary", "response-service-ai-secondary")]
    [TestCase(TargetPlatform.Linux, DnsResponseTags.DomesticPrimary, DnsResponseTags.DomesticSecondary)]
    [TestCase(TargetPlatform.Linux, DnsResponseTags.GlobalPrimary, DnsResponseTags.GlobalSecondary)]
    [TestCase(TargetPlatform.Windows, "response-service-ai-primary", "response-service-ai-secondary")]
    [TestCase(TargetPlatform.Windows, DnsResponseTags.DomesticPrimary, DnsResponseTags.DomesticSecondary)]
    [TestCase(TargetPlatform.Windows, DnsResponseTags.GlobalPrimary, DnsResponseTags.GlobalSecondary)]
    public void DesktopAddressPoolsPreferIpv4BeforeEmptyAnswersWithoutUsingExpiredCache(
        TargetPlatform platform, string primaryTag, string secondaryTag)
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(platform));
        List<DnsRule> pool = GetPoolRules(dns.Rules, primaryTag + "-a");
        DnsRule generalPrimary = dns.Rules.Single(rule => rule.Tag == primaryTag);

        Assert.Multiple(() =>
        {
            Assert.That(pool, Has.Count.EqualTo(9));
            Assert.That(pool.All(rule => rule.QueryType?.SequenceEqual(["A"]) == true), Is.True);
            Assert.That(pool.Take(2).All(rule =>
                rule.Action == DnsRuleAction.Evaluate && rule.DisableOptimisticCache is null), Is.True);
            Assert.That(pool[0].Server, Is.EqualTo(generalPrimary.Server));
            Assert.That(pool[1].Tag, Is.EqualTo(secondaryTag + "-a"));
            Assert.That(pool.Skip(2).Take(2).All(rule =>
                rule.Action == DnsRuleAction.Respond
                && rule.ResponseRcode == DnsResponseCode.NoError
                && rule.Race == true
                && rule.IpCidr?.SequenceEqual(["0.0.0.0/0"]) == true
                && rule.RuleSet is null), Is.True,
                "Address races inherit scope from unique response tags, not OR-combined domain matchers.");
            AssertResponses(pool.Skip(4).Take(4).ToList(),
                [primaryTag + "-a", secondaryTag + "-a", primaryTag + "-a", secondaryTag + "-a"],
                [DnsResponseCode.NoError, DnsResponseCode.NoError,
                    DnsResponseCode.NameError, DnsResponseCode.NameError],
                [null, null, null, null]);
            AssertTerminalServfail(pool[^1], generalPrimary.RuleSet);
            Assert.That(dns.Rules.IndexOf(pool[^1]), Is.LessThan(dns.Rules.IndexOf(generalPrimary)));
            Assert.That(generalPrimary.DisableOptimisticCache, Is.Null);
            Assert.That(dns.Optimistic!.Enabled, Is.False);
            Assert.That(dns.Timeout, Is.EqualTo("3s"));
        });
    }

    [TestCase(TargetPlatform.Android)]
    [TestCase(TargetPlatform.Linux)]
    [TestCase(TargetPlatform.Windows)]
    public void DefaultIpv4OnlyPolicyControlsDnsAndRouteIpv6Guards(TargetPlatform platform)
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(DnsProfileBuilder.Plan(BoxForgeProfile.Default.Resolve(platform)));
        RouteConfig route = SingboxRouteEmitter.Emit(RouteProfileBuilder.Plan(BoxForgeProfile.Default.Resolve(platform)));

        Assert.That(BoxForgeProfile.Default.Resolve(platform).Dns.AddressFamily,
            Is.EqualTo(AddressFamilyPolicy.Ipv4Only));
        Assert.That(dns.Strategy, Is.EqualTo(DnsStrategy.Ipv4Only));
        Assert.That(dns.Rules[0].QueryType, Is.EqualTo(new[] { "AAAA" }));
        Assert.That(dns.Rules[0].Rules, Is.Null);
        Assert.That(dns.Rules[0].Rcode, Is.EqualTo(DnsResponseCode.NoError));
        Assert.That(route.Rules.Count(rule =>
            rule.Action == RouteRuleAction.Reject && rule.IpVersion == 6 && rule.RuleSet is null),
            Is.EqualTo(1));
    }

    [TestCase(TargetPlatform.Android, DnsResolverSelectionMode.SequentialFallback)]
    [TestCase(TargetPlatform.Linux, DnsResolverSelectionMode.SequentialFallback)]
    [TestCase(TargetPlatform.Windows, DnsResolverSelectionMode.SequentialFallback)]
    [TestCase(TargetPlatform.Android, DnsResolverSelectionMode.ParallelFastest)]
    [TestCase(TargetPlatform.Linux, DnsResolverSelectionMode.ParallelFastest)]
    [TestCase(TargetPlatform.Windows, DnsResolverSelectionMode.ParallelFastest)]
    public void DualStackPreservesAaaaAcrossAllPoolsRegardlessOfSelectorDetour(
        TargetPlatform platform, DnsResolverSelectionMode selectionMode)
    {
        var profile = BoxForgeProfile.Default.ApplyOverrides(JsonSerializer.SerializeToNode(new
        {
            platforms = new Dictionary<string, object>
            {
                [platform.ToString()] = new { dns = new { address_family = "DualStack", selection_mode = selectionMode.ToString() } }
            }
        })!.AsObject());
        DnsPlan plan = DnsProfileBuilder.Plan(profile.Resolve(platform));
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        Assert.DoesNotThrow(plan.Validate);
        Assert.That(plan.AddressFamily, Is.EqualTo(AddressFamilyPolicy.DualStack));
        Assert.That(plan.SelectionMode, Is.EqualTo(selectionMode));
        Assert.That(dns.Strategy, Is.Null);
        Assert.That(dns.Rules.Any(rule =>
            rule.Action == DnsRuleAction.Predefined && rule.Rcode == DnsResponseCode.NoError), Is.False,
            "DNS classification cannot determine whether a selector or cnip route ultimately chooses DIRECT.");
        var blocks = ResolverBlocks(dns.Rules).ToArray();
        Assert.That(blocks, Has.Length.EqualTo(profile.Resolve(platform).Services.Length + 2));
        Assert.That(dns.Rules[blocks[^1].Start].RuleSet, Is.Null);
        foreach (var pool in ExpectedResolverScopes(profile.Resolve(platform)))
        {
            DnsRule evaluation = dns.Rules.Single(rule => rule.Tag == $"response-{pool.Name}-primary");
            Assert.That(evaluation.Action, Is.EqualTo(DnsRuleAction.Evaluate), pool.Name);
            Assert.That(evaluation.QueryType, Is.Null, pool.Name);
            Assert.That(evaluation.RuleSet, Is.EqualTo(pool.RuleSets), pool.Name);
            Assert.That(evaluation.Server, Is.EqualTo(pool.PrimaryResolver), pool.Name);
        }
    }

    [Test]
    public void PoolsEndWithScopedServfailAndDoNotFallThroughToAnotherPool()
    {
        var plan = CreatePlan(TargetPlatform.Linux);
        DnsConfig dns = SingboxDnsEmitter.Emit(plan);
        var blocks = ResolverBlocks(dns.Rules).ToArray();
        var scopes = ExpectedResolverScopes(BoxForgeProfile.Default.Resolve(TargetPlatform.Linux)).ToArray();
        Assert.That(blocks, Has.Length.EqualTo(scopes.Length));
        for (int index = 0; index < blocks.Length; index++)
        {
            var block = blocks[index];
            var scope = scopes[index];
            string primaryTag = $"response-{scope.Name}-primary";
            string secondaryTag = $"response-{scope.Name}-secondary";
            int primaryIndex = dns.Rules.FindIndex(rule => rule.Tag == primaryTag);
            int terminalIndex = FindTerminalServfailIndex(dns.Rules, primaryIndex, scope.RuleSets);
            int lastResponseIndex = dns.Rules.FindLastIndex(rule =>
                rule.MatchResponse == primaryTag || rule.MatchResponse == secondaryTag);

            Assert.That(terminalIndex, Is.EqualTo(block.End).And.GreaterThan(lastResponseIndex).And.GreaterThan(primaryIndex), primaryTag);
            AssertTerminalServfail(dns.Rules[block.End], scope.RuleSets);
            if (index + 1 < blocks.Length)
                Assert.That(block.End + 1, Is.EqualTo(blocks[index + 1].Start), primaryTag);
        }
    }

    [Test]
    public void ResolverServersHaveStableTransportIdentityAndCachePolicy()
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(TargetPlatform.Linux));
        Dictionary<string, HttpsDnsServer> servers = dns.Servers
            .OfType<HttpsDnsServer>()
            .ToDictionary(server => server.Tag!, StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(servers.Keys, Does.Contain(SingboxTags.DirectAliDns));
            Assert.That(servers.Keys, Does.Contain(SingboxTags.DirectAliDnsSecondary));
            Assert.That(servers.Keys, Does.Contain(SingboxTags.ProxyCloudflareDns));
            Assert.That(servers.Keys, Does.Contain(SingboxTags.ProxyGoogleDns));
            Assert.That(JsonSerializer.SerializeToElement<DnsServer>(servers[SingboxTags.DirectAliDns]).GetProperty("type").GetString(), Is.EqualTo("https"));
            Assert.That(servers[SingboxTags.DirectAliDns].Server, Is.EqualTo("223.5.5.5"));
            Assert.That(servers[SingboxTags.DirectAliDns].Tls?.ServerName, Is.EqualTo("dns.alidns.com"));
            Assert.That(servers[SingboxTags.DirectAliDnsSecondary].Server, Is.EqualTo("223.6.6.6"));
            Assert.That(servers[SingboxTags.DirectAliDnsSecondary].Tls?.ServerName, Is.EqualTo("dns.alidns.com"));
            Assert.That(servers[SingboxTags.ProxyCloudflareDns].Server, Is.EqualTo("1.1.1.1"));
            Assert.That(servers[SingboxTags.ProxyCloudflareDns].Tls?.ServerName, Is.EqualTo("cloudflare-dns.com"));
            Assert.That(servers[SingboxTags.ProxyGoogleDns].Server, Is.EqualTo("8.8.8.8"));
            Assert.That(servers[SingboxTags.ProxyGoogleDns].Tls?.ServerName, Is.EqualTo("dns.google"));
            Assert.That(servers[SingboxTags.DirectAliDns].Detour, Is.Null);
            Assert.That(servers[SingboxTags.DirectAliDnsSecondary].Detour, Is.Null);
            Assert.That(servers[SingboxTags.ProxyCloudflareDns].Detour, Is.EqualTo(SingboxTags.MainProxyGroup));
            Assert.That(servers[SingboxTags.ProxyGoogleDns].Detour, Is.EqualTo(SingboxTags.MainProxyGroup));
            Assert.That(dns.CacheCapacity, Is.EqualTo(4096));
            Assert.That(dns.Final, Is.EqualTo(SingboxTags.ProxyCloudflareDns));
            Assert.That(dns.Optimistic!.Enabled, Is.False);
            Assert.That(dns.Optimistic!.Timeout, Is.Null);
            Assert.That(dns.ReverseMapping, Is.True);
        });
    }

    [Test]
    public void BuilderDoesNotEmitNodeDomainSpecificDnsRules()
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(TargetPlatform.Linux));

        Assert.That(dns.Rules.Any(rule => rule.Domain is not null), Is.False);
    }

    [Test]
    public void TailscaleResolverDisablesOptimisticCache()
    {
        DnsConfig dns = SingboxDnsEmitter.Emit(CreatePlan(TargetPlatform.Linux, tailscaleEnabled: true));
        DnsRule tailscaleRule = dns.Rules.Single(rule =>
            rule.PreferredBy?.Contains(SingboxTags.TailscaleDns) == true);

        Assert.That(tailscaleRule.DisableOptimisticCache, Is.True);
    }

    [TestCase(DnsAddressMode.RealIp)]
    [TestCase(DnsAddressMode.FakeIp)]
    public void LocalNamespacesUseSystemDnsBeforeAnyRemotePool(DnsAddressMode mode)
    {
        var plan = CreatePlan(TargetPlatform.Linux) with { AddressMode = mode,
            FakeIp = mode == DnsAddressMode.FakeIp ? new FakeIpPlan("198.18.0.0/15", null, [], []) : null };
        var dns = SingboxDnsEmitter.Emit(plan);
        var local = dns.Rules.Single(rule => rule.Server == SingboxTags.LocalDns);
        Assert.That(dns.Servers.OfType<LocalDnsServer>().Single().Tag, Is.EqualTo(SingboxTags.LocalDns));
        Assert.That(local.DomainSuffix, Is.EqualTo(new[] { "home.arpa", "internal", "lan", "local", "localdomain", "localhost" }));
        Assert.That(dns.Rules.IndexOf(local), Is.LessThan(dns.Rules.FindIndex(rule => rule.Action == DnsRuleAction.Evaluate)));
        Assert.That(local.Action, Is.EqualTo(DnsRuleAction.Route));
    }

    [TestCase(AddressFamilyPolicy.Ipv4Only)]
    [TestCase(AddressFamilyPolicy.DualStack)]
    public void SequentialAddressFallbackRequiresAnAddressBeforeAcceptingPrimary(AddressFamilyPolicy family)
    {
        var dns = SingboxDnsEmitter.Emit(CreatePlan(TargetPlatform.Android, addressFamily: family));
        foreach (string type in family == AddressFamilyPolicy.Ipv4Only ? new[] { "A" } : new[] { "A", "AAAA" })
        {
            var pool = GetPoolRules(dns.Rules, "response-service-ai-primary-" + type.ToLowerInvariant());
            Assert.That(pool, Has.Count.EqualTo(9));
            Assert.That(pool[0].Action, Is.EqualTo(DnsRuleAction.Evaluate));
            Assert.That(pool[0].Timeout, Is.EqualTo("2s"));
            Assert.That(pool[1].IpCidr, Is.EqualTo(new[] { type == "A" ? "0.0.0.0/0" : "::/0" }));
            Assert.That(pool[2].Action, Is.EqualTo(DnsRuleAction.Evaluate));
            Assert.That(pool[3].IpCidr, Is.EqualTo(pool[1].IpCidr));
            Assert.That(pool.Skip(4).Take(4).Select(rule => rule.ResponseRcode), Is.EqualTo(new[]
            {
                DnsResponseCode.NoError, DnsResponseCode.NoError, DnsResponseCode.NameError, DnsResponseCode.NameError
            }));
            Assert.That(pool.All(rule => rule.Race is null), Is.True);
        }
    }

    private static void AssertSequentialFallbackPool(
        List<DnsRule> rules,
        string primaryTag,
        string secondaryTag,
        IReadOnlyList<string>? expectedRuleSets,
        string expectedPrimaryServer,
        string expectedSecondaryServer)
    {
        int primaryIndex = rules.FindIndex(rule => rule.Tag == primaryTag);
        int secondaryIndex = rules.FindIndex(rule => rule.Tag == secondaryTag);
        Assert.That(primaryIndex, Is.GreaterThanOrEqualTo(0), primaryTag);
        Assert.That(secondaryIndex, Is.EqualTo(primaryIndex + 3), secondaryTag);

        DnsRule primary = rules[primaryIndex];
        DnsRule secondary = rules[secondaryIndex];
        List<DnsRule> primaryResponses = rules
            .Skip(primaryIndex + 1)
            .Take(2)
            .ToList();
        List<DnsRule> secondaryResponses = rules
            .Skip(secondaryIndex + 1)
            .Take(2)
            .ToList();
        int terminalIndex = secondaryIndex + 3;

        Assert.Multiple(() =>
        {
            AssertEvaluate(primary, expectedRuleSets, expectedPrimaryServer,
                primaryTag, "2s");
            AssertEvaluate(secondary, expectedRuleSets, expectedSecondaryServer,
                secondaryTag, null);
            AssertResponses(primaryResponses,
                [primaryTag, primaryTag],
                [DnsResponseCode.NoError, DnsResponseCode.NameError],
                [null, null]);
            AssertResponses(secondaryResponses,
                [secondaryTag, secondaryTag],
                [DnsResponseCode.NoError, DnsResponseCode.NameError],
                [null, null]);
            AssertTerminalServfail(rules[terminalIndex], expectedRuleSets);
        });
    }

    private static IEnumerable<(int Start, int End)> ResolverBlocks(List<DnsRule> rules)
    {
        int start = -1;
        for (int index = 0; index < rules.Count; index++)
        {
            DnsRule rule = rules[index];
            if (start < 0 && rule.Action == DnsRuleAction.Evaluate) start = index;
            if (start >= 0 && rule.Action == DnsRuleAction.Predefined
                && rule.Rcode == DnsResponseCode.ServerFailure && rule.QueryType is null)
            {
                yield return (start, index);
                start = -1;
            }
        }
    }

    private static List<DnsRule> GetPoolRules(
        List<DnsRule> rules,
        string primaryTag)
    {
        int start = rules.FindIndex(rule => rule.Tag == primaryTag);
        int end = rules.FindIndex(start, rule =>
            rule.Action == DnsRuleAction.Predefined
            && rule.Rcode == DnsResponseCode.ServerFailure);
        return rules.Skip(start).Take(end - start + 1).ToList();
    }

    private static List<DnsRule> MatchingResponses(
        List<DnsRule> pool,
        DnsResponseCode? primary,
        DnsResponseCode? secondary) =>
        pool.Where(rule => rule.Action == DnsRuleAction.Respond
                && rule.ResponseRcode == (rule.MatchResponse ==
                    "response-service-ai-primary" ? primary : secondary))
            .ToList();

    private static void AssertParallelFastestPool(
        List<DnsRule> rules,
        string primaryTag,
        string secondaryTag,
        IReadOnlyList<string>? expectedRuleSets,
        string expectedPrimaryServer,
        string expectedSecondaryServer)
    {
        int primaryIndex = rules.FindIndex(rule => rule.Tag == primaryTag);
        int secondaryIndex = rules.FindIndex(rule => rule.Tag == secondaryTag);
        Assert.That(primaryIndex, Is.GreaterThanOrEqualTo(0), primaryTag);
        Assert.That(secondaryIndex, Is.EqualTo(primaryIndex + 1), secondaryTag);

        DnsRule primary = rules[primaryIndex];
        DnsRule secondary = rules[secondaryIndex];
        List<DnsRule> responses = rules.Skip(secondaryIndex + 1).Take(4).ToList();
        int terminalIndex = secondaryIndex + 5;
        string[] responseOrder =
        [
            primaryTag,
            secondaryTag,
            primaryTag,
            secondaryTag
        ];
        DnsResponseCode[] responseCodes =
        [
            DnsResponseCode.NoError,
            DnsResponseCode.NoError,
            DnsResponseCode.NameError,
            DnsResponseCode.NameError
        ];

        Assert.Multiple(() =>
        {
            AssertEvaluate(primary, expectedRuleSets, expectedPrimaryServer,
                primaryTag, null);
            AssertEvaluate(secondary, expectedRuleSets, expectedSecondaryServer,
                secondaryTag, null);
            AssertResponses(responses, responseOrder, responseCodes,
                [true, true, null, null]);
            AssertTerminalServfail(rules[terminalIndex], expectedRuleSets);
        });
    }

    private static void AssertEvaluate(
        DnsRule rule,
        IReadOnlyList<string>? expectedRuleSets,
        string expectedServer,
        string expectedTag,
        string? expectedTimeout)
    {
        Assert.Multiple(() =>
        {
            Assert.That(rule.Action, Is.EqualTo(DnsRuleAction.Evaluate));
            Assert.That(rule.Server, Is.EqualTo(expectedServer));
            Assert.That(rule.Tag, Is.EqualTo(expectedTag));
            Assert.That(rule.RuleSet, Is.EqualTo(expectedRuleSets));
            Assert.That(rule.Timeout, Is.EqualTo(expectedTimeout));
        });
    }

    private static void AssertResponses(
        List<DnsRule> responses,
        string[] expectedTags,
        DnsResponseCode[] expectedCodes,
        bool?[] expectedRace)
    {
        Assert.Multiple(() =>
        {
            Assert.That(responses.Select(rule => rule.MatchResponse),
                Is.EqualTo(expectedTags));
            Assert.That(responses.Select(rule => rule.ResponseRcode),
                Is.EqualTo(expectedCodes));
            Assert.That(responses.Select(rule => rule.Race), Is.EqualTo(expectedRace));
            Assert.That(responses.All(rule => rule.Action == DnsRuleAction.Respond),
                Is.True);
            Assert.That(responses.All(rule => rule.RuleSet is null), Is.True,
                "Responses inherit their evaluate scope through match_response.");
        });
    }

    private static void AssertTerminalServfail(
        DnsRule rule,
        IReadOnlyList<string>? expectedRuleSets)
    {
        Assert.Multiple(() =>
        {
            Assert.That(rule.Action, Is.EqualTo(DnsRuleAction.Predefined));
            Assert.That(rule.Rcode, Is.EqualTo(DnsResponseCode.ServerFailure));
            Assert.That(rule.RuleSet, Is.EqualTo(expectedRuleSets));
        });
    }

    private static int FindTerminalServfailIndex(
        List<DnsRule> rules,
        int poolStartIndex,
        IReadOnlyList<string>? ruleSets) => rules.FindIndex(poolStartIndex, rule =>
        rule.Action == DnsRuleAction.Predefined
        && rule.Rcode == DnsResponseCode.ServerFailure
        && ((rule.RuleSet is null && ruleSets is null)
            || (rule.RuleSet is not null && ruleSets is not null
                && rule.RuleSet.SequenceEqual(ruleSets))));

    private static int FindRuleSetIndex(List<DnsRule> rules, string ruleSet) =>
        rules.FindIndex(rule => rule.RuleSet?.Contains(ruleSet) == true);

    private static IReadOnlyList<string> ExpectedServiceTags(ServiceDefinition service) =>
        service.Domain.IsEmpty ? service.RuleSets : [.. service.RuleSets, $"service-{service.Id}-domains"];

    private static IEnumerable<(string Name, IReadOnlyList<string>? RuleSets, string PrimaryResolver, string SecondaryResolver)>
        ExpectedResolverScopes(ResolvedProfile profile)
    {
        foreach (var service in profile.Services.Where(service => service.PrecedesDomesticRoutes))
            yield return ($"service-{service.Id}", ExpectedServiceTags(service),
                SingboxTags.ServiceDns(service.Id, "cloudflare"), SingboxTags.ServiceDns(service.Id, "google"));
        yield return ("domestic", new[] { RuleSetTags.Cn }, SingboxTags.DirectAliDns, SingboxTags.DirectAliDnsSecondary);
        foreach (var service in profile.Services.Where(service => !service.PrecedesDomesticRoutes))
            yield return ($"service-{service.Id}", ExpectedServiceTags(service),
                SingboxTags.ServiceDns(service.Id, "cloudflare"), SingboxTags.ServiceDns(service.Id, "google"));
        yield return ("global", null, SingboxTags.ProxyCloudflareDns, SingboxTags.ProxyGoogleDns);
    }

    private static DnsPlan CreatePlan(
        TargetPlatform platform, bool tailscaleEnabled = false, AddressFamilyPolicy? addressFamily = null) =>
        DnsProfileBuilder.Plan(BoxForgeProfile.Default.ApplyOverrides(JsonSerializer.SerializeToNode(new
        {
            features = new { tailscale = new { enabled = tailscaleEnabled } },
            dns = addressFamily is null ? null : new { address_family = addressFamily.ToString() }
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull })!.AsObject()).Resolve(platform));
}
