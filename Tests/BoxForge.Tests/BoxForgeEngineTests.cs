using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoxForge.Builders;
using BoxForge.Configuration;
using BoxForge.Engine;
using BoxForge.Exceptions;
using BoxForge.Models;
using BoxForge.Models.Singbox;
using BoxForge.Models.Intermediate;
using BoxForge.Models.Clash;
using BoxForge.Parsers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YamlDotNet.Core;

namespace BoxForge.Tests;

[TestFixture]
public sealed class BoxForgeEngineTests
{
    private const string ValidYaml = """
        proxies:
          - name: test
            type: ss
            server: node.example.com
            port: 443
            cipher: aes-128-gcm
            password: test-only
        """;

    [Test]
    public async Task InlineServerCertificateSurvivesYamlConversionOnEveryPlatform()
    {
        using var key = ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=node.example.com", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string pem = certificate.ExportCertificatePem();
        string yaml = """
            proxies:
              - name: test-ca
                type: trojan
                server: node.example.com
                port: 443
                password: test-only
                certificate: |-
            """ + "\n" + string.Join("\n", pem.Split('\n').Select(line => "      " + line));
        using ServiceProvider provider = CreateProvider();
        var bundle = await provider.GetRequiredService<IBoxForgeEngine>().ConvertAsync(
            new ConversionRequest("certificate", yaml, Enum.GetValues<TargetPlatform>()));
        Assert.That(bundle.Artifacts, Has.Count.EqualTo(3));
        foreach (var artifact in bundle.Artifacts)
        {
            using var document = JsonDocument.Parse(artifact.Content);
            JsonElement outbound = document.RootElement.GetProperty("outbounds").EnumerateArray()
                .Single(item => item.GetProperty("tag").GetString() == "test-ca");
            Assert.That(outbound.GetProperty("tls").GetProperty("certificate").GetString(), Is.EqualTo(pem));
        }
    }

    [Test]
    public async Task CertificateFingerprintSurvivesYamlConversionOnEveryPlatform()
    {
        const string yaml = """
            proxies:
              - name: pinned
                type: trojan
                server: node.example.com
                port: 443
                password: test-only
                fingerprint: "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f"
            """;
        using ServiceProvider provider = CreateProvider();
        var bundle = await provider.GetRequiredService<IBoxForgeEngine>().ConvertAsync(
            new ConversionRequest("fingerprint", yaml, Enum.GetValues<TargetPlatform>()));
        Assert.That(bundle.Artifacts, Has.Count.EqualTo(3));
        foreach (var artifact in bundle.Artifacts)
        {
            using var document = JsonDocument.Parse(artifact.Content);
            JsonElement outbound = document.RootElement.GetProperty("outbounds").EnumerateArray()
                .Single(item => item.GetProperty("tag").GetString() == "pinned");
            Assert.That(outbound.GetProperty("tls").GetProperty("certificate_sha256")[0].GetString(),
                Is.EqualTo("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="));
        }
    }

    [Test]
    public async Task TuicRelayModesSurviveCompleteMultiPlatformConversion()
    {
        string yaml = "proxies:\n";
        foreach (string mode in new[] { "native", "quic", "uos" })
        {
            yaml += $"  - name: tuic-{mode}\n    type: tuic\n    server: node.example.com\n    port: 443\n"
                + "    uuid: 00000000-0000-4000-8000-000000000001\n    password: \"\"\n"
                + (mode == "uos" ? "    udp-over-stream: true\n    udp-over-stream-version: 2\n"
                    : $"    udp-relay-mode: {mode}\n");
        }
        using ServiceProvider provider = CreateProvider();
        var bundle = await provider.GetRequiredService<IBoxForgeEngine>().ConvertAsync(
            new ConversionRequest("tuic", yaml, Enum.GetValues<TargetPlatform>()));
        Assert.That(bundle.Artifacts, Has.Count.EqualTo(3));
        foreach (var artifact in bundle.Artifacts)
        {
            using var document = JsonDocument.Parse(artifact.Content);
            var outbounds = document.RootElement.GetProperty("outbounds").EnumerateArray().ToArray();
            var nodes = outbounds.Where(item => item.GetProperty("type").GetString() == "tuic").ToArray();
            Assert.That(nodes, Has.Length.EqualTo(3));
            foreach (var node in nodes)
            {
                Assert.That(node.GetProperty("tls").GetProperty("alpn")[0].GetString(), Is.EqualTo("h3"));
                Assert.That(node.GetProperty("password").GetString(), Is.Empty);
                string tag = node.GetProperty("tag").GetString()!;
                Assert.That(outbounds.Any(group => group.GetProperty("type").GetString() == "selector"
                    && group.GetProperty("outbounds").EnumerateArray().Any(member => member.GetString() == tag)), Is.True);
                if (tag == "tuic-uos") Assert.That(node.GetProperty("udp_over_stream").GetBoolean(), Is.True);
                else Assert.That(node.GetProperty("udp_relay_mode").GetString(), Is.EqualTo(tag[5..]));
            }
        }
    }

    [TestCase("sample")]
    [TestCase("Sample")]
    [TestCase("配置名 ")]
    public async Task CacheIdentityIsStableAndSeparatesRequestNamesAndPlatforms(string name)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest(name, ValidYaml, Enum.GetValues<TargetPlatform>());
        ConversionBundle first = await engine.ConvertAsync(request);
        ConversionBundle second = await engine.ConvertAsync(request);
        var identities = new List<string>();

        foreach (var artifact in first.Artifacts)
        {
            using var document = JsonDocument.Parse(artifact.Content);
            string actual = document.RootElement.GetProperty("experimental").GetProperty("cache_file")
                .GetProperty("cache_id").GetString()!;
            identities.Add(actual);
            Assert.That(actual, Does.Match("^[0-9a-f]{64}$"));
            Assert.That(second.Artifacts.Single(item => item.Platform == artifact.Platform).Content,
                Is.EqualTo(artifact.Content));
        }

        Assert.That(identities.Distinct().Count(), Is.EqualTo(3));
        foreach (string changedName in new[] { name + "-other", name.ToUpperInvariant(), name.Trim() }
            .Where(value => value != name).Distinct())
        {
            ConversionBundle renamed = await engine.ConvertAsync(request with { Name = changedName });
            foreach (var artifact in renamed.Artifacts)
            {
                using var document = JsonDocument.Parse(artifact.Content);
                Assert.That(document.RootElement.GetProperty("experimental").GetProperty("cache_file")
                    .GetProperty("cache_id").GetString(), Is.Not.AnyOf(identities.ToArray()));
            }
        }
    }

    [TestCase("{\"dns\":{\"resolvers\":{\"domestic_secondary\":{\"server\":\"119.29.29.29\",\"server_name\":\"doh.pub\"}}}}", true)]
    [TestCase("{\"dns\":{\"resolvers\":{\"domestic_secondary\":{\"server\":\"223.5.5.5\"}}}}", true)]
    [TestCase("{\"dns\":{\"resolvers\":{\"domestic_primary\":{\"server_name\":\"alternate.example\"}}}}", true)]
    [TestCase("{\"dns\":{\"local_domain_suffixes\":{\"append\":[\"corp.example\"]}}}", true)]
    [TestCase("{\"log\":{\"level\":\"Debug\"}}", false)]
    [TestCase("{\"features\":{\"api\":{\"enabled\":true,\"listen_port\":9091}}}", false)]
    [TestCase("{\"features\":{\"tailscale\":{\"accept_routes\":false,\"on_demand\":false}}}", false)]
    [TestCase("{\"dns\":{\"address_family\":\"DualStack\"}}", true)]
    [TestCase("{\"dns\":{\"selection_mode\":\"SequentialFallback\"}}", true)]
    [TestCase("{\"dns\":{\"address_mode\":\"FakeIp\"}}", true)]
    [TestCase("{\"dns\":{\"address_mode\":\"FakeIp\",\"fakeip\":{\"inet4_range\":\"198.18.0.0/16\"}}}", true)]
    [TestCase("{\"dns\":{\"address_mode\":\"FakeIp\",\"fakeip\":{\"realip_domains\":{\"replace\":[\"example.com\"]}}}}", true)]
    [TestCase("{\"dns\":{\"fakeip\":{\"realip_domains\":{\"replace\":[\"example.com\"]}}}}", false)]
    [TestCase("{\"dns\":{\"fakeip\":{\"inet6_range\":\"2001:3::/48\"}}}", false)]
    [TestCase("{\"dns\":{\"timeout\":\"5s\"}}", true)]
    [TestCase("{\"route\":{\"block\":{\"domain_suffix\":{\"append\":[\"custom.example\"]}}}}", true)]
    [TestCase("""{"route":{"services":{"patch":[{"id":"ai","domain":{"append":["extra.example"]}}]}}}""", true)]
    [TestCase("{\"tuning\":{\"connect_timeout\":\"11s\"}}", false)]
    public async Task CacheIdentityTracksEffectiveDnsConfiguration(string overlay, bool changesIdentity)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest("dns-identity", ValidYaml, [TargetPlatform.Linux]);
        using var before = JsonDocument.Parse((await engine.ConvertAsync(request)).Artifacts.Single().Content);
        using var after = JsonDocument.Parse((await engine.ConvertAsync(request with
        {
            Profile = JsonNode.Parse(overlay)!.AsObject()
        })).Artifacts.Single().Content);
        string? original = before.RootElement.GetProperty("experimental").GetProperty("cache_file").GetProperty("cache_id").GetString();
        string? changed = after.RootElement.GetProperty("experimental").GetProperty("cache_file").GetProperty("cache_id").GetString();
        Assert.That(changed == original, Is.EqualTo(!changesIdentity));
    }

    [Test]
    public async Task FakeIpModeEmitsSyntheticDnsAndPersistsMappings()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest("fakeip", ValidYaml, [TargetPlatform.Linux]);
        using var fakeIp = JsonDocument.Parse((await engine.ConvertAsync(request with
        {
            Profile = JsonNode.Parse("""{"dns":{"address_mode":"FakeIp"}}""")!.AsObject()
        })).Artifacts.Single().Content);
        JsonElement fakeIpDns = fakeIp.RootElement.GetProperty("dns");
        JsonElement fakeIpServers = fakeIpDns.GetProperty("servers");
        JsonElement fakeIpCache = fakeIp.RootElement.GetProperty("experimental").GetProperty("cache_file");
        Assert.Multiple(() =>
        {
            Assert.That(fakeIpServers.EnumerateArray().Any(server =>
                server.GetProperty("type").GetString() == "fakeip"
                && server.GetProperty("tag").GetString() == SingboxTags.FakeIpDns
                && server.GetProperty("inet4_range").GetString() == "198.18.0.0/15"
                && !server.TryGetProperty("inet6_range", out _)), Is.True);
            Assert.That(fakeIpDns.GetProperty("rules").EnumerateArray().Any(rule =>
                rule.TryGetProperty("server", out JsonElement server)
                && server.GetString() == SingboxTags.FakeIpDns
                && rule.GetProperty("action").GetString() == "route"), Is.True);
            Assert.That(fakeIpCache.GetProperty("store_fakeip").GetBoolean(), Is.True);
        });

        using var realIp = JsonDocument.Parse((await engine.ConvertAsync(request)).Artifacts.Single().Content);
        JsonElement realIpDns = realIp.RootElement.GetProperty("dns");
        Assert.Multiple(() =>
        {
            Assert.That(realIpDns.GetProperty("servers").EnumerateArray().Any(server =>
                server.GetProperty("type").GetString() == "fakeip"), Is.False);
            Assert.That(realIpDns.GetProperty("rules").EnumerateArray().Any(rule =>
                rule.TryGetProperty("server", out JsonElement server)
                && server.GetString() == SingboxTags.FakeIpDns), Is.False);
            Assert.That(realIp.RootElement.GetProperty("experimental").GetProperty("cache_file")
                .TryGetProperty("store_fakeip", out _), Is.False);
        });
    }

    [Test]
    public async Task MultiPlatformRequestMatchesSeparateConversionsAndDoesNotChangeCachedProfiles()
    {
        using ServiceProvider provider = CreateProvider();
        var host = provider.GetRequiredService<BoxForgeProfile>();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var platforms = Enum.GetValues<TargetPlatform>();
        var cached = platforms.ToDictionary(platform => platform, platform => host.Resolve(platform));
        var overlay = JsonNode.Parse("""
            {"tuning":{"connect_timeout":"11s"},
             "platforms":{"Linux":{"tuning":{"connect_timeout":"13s"}}}}
            """)!.AsObject();
        string snapshot = overlay.ToJsonString();
        var request = new ConversionRequest("request-snapshot", ValidYaml, platforms) { Profile = overlay };
        var defaults = await engine.ConvertAsync(request with { Profile = null });
        var combined = await engine.ConvertAsync(request);
        foreach (var artifact in combined.Artifacts)
        {
            var separate = await engine.ConvertAsync(request with { Platforms = new[] { artifact.Platform } });
            Assert.That(artifact.Content, Is.EqualTo(separate.Artifacts.Single().Content));
            using var document = JsonDocument.Parse(artifact.Content);
            var proxy = document.RootElement.GetProperty("outbounds").EnumerateArray()
                .Single(outbound => outbound.TryGetProperty("server", out _));
            Assert.That(proxy.GetProperty("connect_timeout").GetString(),
                Is.EqualTo(artifact.Platform == TargetPlatform.Linux ? "13s" : "11s"));
        }
        Assert.That(overlay.ToJsonString(), Is.EqualTo(snapshot));
        overlay["tuning"]!["connect_timeout"] = "17s";
        var changed = await engine.ConvertAsync(request);
        Assert.That(changed.Artifacts.Single(artifact => artifact.Platform == TargetPlatform.Windows).Content,
            Is.Not.EqualTo(combined.Artifacts.Single(artifact => artifact.Platform == TargetPlatform.Windows).Content));
        var after = await engine.ConvertAsync(request with { Profile = null });
        foreach (var artifact in defaults.Artifacts)
        {
            Assert.That(after.Artifacts.Single(item => item.Platform == artifact.Platform).Content, Is.EqualTo(artifact.Content));
            Assert.That(host.Resolve(artifact.Platform), Is.SameAs(cached[artifact.Platform]));
        }
    }

    [TestCase("{\"platforms\":{\"Linux\":{\"typo\":true}}}", false)]
    [TestCase("{\"platforms\":{\"Linux\":{\"tuning\":{\"connect_timeout\":\"0s\"}}}}", true)]
    public async Task RequestPlatformValidationMatchesSinglePlatformResolution(string json, bool validForWindows)
    {
        using ServiceProvider provider = CreateProvider();
        var host = provider.GetRequiredService<BoxForgeProfile>();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var overlay = JsonNode.Parse(json)!.AsObject();
        var request = new ConversionRequest("request-validation", ValidYaml, [TargetPlatform.Windows]) { Profile = overlay };
        if (validForWindows)
        {
            Assert.DoesNotThrow(() => host.Resolve(TargetPlatform.Windows, overlay));
            Assert.That((await engine.ConvertAsync(request)).Artifacts.Count, Is.EqualTo(1));
            request = request with { Platforms = [TargetPlatform.Linux] };
        }
        var expected = Assert.Throws<ProfileValidationException>(() => host.Resolve(request.Platforms.Single(), overlay));
        var actual = await Assert.ThrowsAsync<ProfileValidationException>(() => engine.ConvertAsync(request));
        Assert.That(actual!.Diagnostics, Is.EqualTo(expected!.Diagnostics));
    }

    [TestCase("rename")]
    [TestCase("add")]
    [TestCase("remove")]
    [TestCase("reorder")]
    [TestCase("metadata")]
    [TestCase("connection")]
    public async Task CacheIdentitySurvivesNodeChanges(string change)
    {
        string firstNode = ValidYaml["proxies:\n".Length..];
        string secondNode = firstNode.Replace("name: test", "name: second", StringComparison.Ordinal);
        string yaml = "proxies:\n" + firstNode + "\n" + secondNode;
        string changedYaml = change switch
        {
            "rename" => yaml.Replace("name: test", "name: renamed", StringComparison.Ordinal),
            "add" => yaml + "\n" + firstNode.Replace("name: test", "name: third", StringComparison.Ordinal),
            "remove" => ValidYaml,
            "reorder" => "proxies:\n" + secondNode + "\n" + firstNode,
            "metadata" => yaml + "\n    metadata: { remaining: 9GB }",
            "connection" => yaml.Replace("node.example.com", "other.example.com", StringComparison.Ordinal),
            _ => throw new AssertionException("Unexpected mutation.")
        };
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest("stable", yaml, Enum.GetValues<TargetPlatform>());
        ConversionBundle before = await engine.ConvertAsync(request);
        ConversionBundle after = await engine.ConvertAsync(request with { ClashYaml = changedYaml });
        foreach (var artifact in before.Artifacts)
        {
            using var original = JsonDocument.Parse(artifact.Content);
            using var changed = JsonDocument.Parse(after.Artifacts.Single(item => item.Platform == artifact.Platform).Content);
            Assert.That(changed.RootElement.GetProperty("experimental").GetProperty("cache_file").GetProperty("cache_id").GetString(),
                Is.EqualTo(original.RootElement.GetProperty("experimental").GetProperty("cache_file").GetProperty("cache_id").GetString()));
        }
    }

    [Test]
    public async Task SourceIpv4ConstraintUsesOverrideOnlyWhenGlobalResolverAllowsIpv6(
        [Values("vless", "trojan", "ss", "hysteria2", "anytls", "tuic")] string protocol,
        [Values] AddressFamilyPolicy family)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest("node-address-family",
            AddressFamilyYaml(protocol, ("constrained", "ipv4"), ("unconstrained", null)),
            Enum.GetValues<TargetPlatform>())
        { Profile = AddressFamilyProfile(family) };
        ConversionBundle bundle = await engine.ConvertAsync(request);

        foreach (var artifact in bundle.Artifacts)
        {
            using var document = JsonDocument.Parse(artifact.Content);
            JsonElement root = document.RootElement;
            var nodes = root.GetProperty("outbounds").EnumerateArray()
                .Where(node => node.TryGetProperty("server", out _))
                .ToDictionary(node => node.GetProperty("tag").GetString()!);
            bool constrainedResolver = nodes["constrained"].TryGetProperty("domain_resolver", out var resolver);
            bool needsOverride = family == AddressFamilyPolicy.DualStack;
            Assert.Multiple(() =>
            {
                Assert.That(constrainedResolver, Is.EqualTo(needsOverride), artifact.Platform.ToString());
                Assert.That(nodes["unconstrained"].TryGetProperty("domain_resolver", out _), Is.False,
                    "Omission must inherit the platform resolver without adding a per-node restriction.");
            });
            if (needsOverride)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(resolver.GetProperty("server").GetString(), Is.EqualTo(SingboxTags.DirectAliDns));
                    Assert.That(resolver.GetProperty("strategy").GetString(), Is.EqualTo("ipv4_only"));
                    Assert.That(resolver.GetProperty("disable_optimistic_cache").GetBoolean(), Is.True);
                    Assert.That(root.GetProperty("route").GetProperty("default_domain_resolver").TryGetProperty("strategy", out _), Is.False,
                        "The source constraint must not narrow the platform default for other nodes.");
                });
            }
            else
                Assert.That(root.GetProperty("route").GetProperty("default_domain_resolver").GetProperty("strategy").GetString(),
                    Is.EqualTo("ipv4_only"));
        }
    }

    [TestCase("vless")]
    [TestCase("trojan")]
    [TestCase("ss")]
    [TestCase("hysteria2")]
    [TestCase("anytls")]
    [TestCase("tuic")]
    public async Task SourceAddressFamilyResolversBelongToEachNodeAndEachOutput(string protocol)
    {
        RecordingConfigBuilder? recordingBuilder = null;
        using ServiceProvider provider = CreateProvider(_ =>
            recordingBuilder = new RecordingConfigBuilder(new SingboxConfigBuilder()));
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest("isolated-resolvers",
            AddressFamilyYaml(protocol, ("first", "ipv4"), ("second", "ipv4")),
            Enum.GetValues<TargetPlatform>())
        { Profile = AddressFamilyProfile(AddressFamilyPolicy.DualStack) };
        ConversionBundle first = await engine.ConvertAsync(request);
        ConversionBundle second = await engine.ConvertAsync(request);
        DnsResolverOptions[] resolvers = recordingBuilder!.Configurations
            .SelectMany(config => config.Outbounds.OfType<ProxyOutbound>()).Select(node => node.DomainResolver!).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(resolvers, Has.Length.EqualTo(12));
            Assert.That(resolvers, Is.All.Not.Null);
            Assert.That(resolvers.Distinct(ReferenceEqualityComparer.Instance).Count(), Is.EqualTo(resolvers.Length),
                "Nodes, platforms and repeated engine builds must receive separate resolver objects.");
            Assert.That(second.Artifacts.Select(artifact => artifact.Content),
                Is.EqualTo(first.Artifacts.Select(artifact => artifact.Content)));
        });

        var unconstrained = await engine.ConvertAsync(request with
        {
            ClashYaml = AddressFamilyYaml(protocol, ("first", null), ("second", null))
        });
        foreach (var artifact in unconstrained.Artifacts)
        {
            using var document = JsonDocument.Parse(artifact.Content);
            Assert.That(document.RootElement.GetProperty("outbounds").EnumerateArray()
                .Where(node => node.TryGetProperty("server", out _))
                .Any(node => node.TryGetProperty("domain_resolver", out _)), Is.False,
                "A prior constrained request must not affect the next request's unconstrained nodes.");
        }
    }

    [TestCase("ipv6")]
    [TestCase("dual")]
    [TestCase("ipv4-prefer")]
    [TestCase("ipv6-prefer")]
    [TestCase("null")]
    public async Task UnsupportedSourceAddressFamiliesStillRejectEveryProtocol(string sourceFamily)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        foreach (string protocol in new[] { "vless", "trojan", "ss", "hysteria2", "anytls", "tuic" })
        {
            var request = new ConversionRequest("unsupported-family",
                AddressFamilyYaml(protocol, ("unsafe", sourceFamily)), [TargetPlatform.Linux])
            { Profile = AddressFamilyProfile(AddressFamilyPolicy.DualStack) };
            var error = await Assert.ThrowsAsync<BoxForgeConversionException>(() => engine.ConvertAsync(request));
            Assert.That(error!.InnerException, Is.TypeOf<NodeParseException>());
            Assert.That(error.InnerException!.Message, Does.Contain("ip-version").And.Contain("unsafe"), protocol);
        }
    }

    [TestCase("metadata: &loop {next: *loop}")]
    [TestCase("metadata: &loop [*loop]")]
    [TestCase("metadata: &one {next: &two {next: *one}}")]
    public async Task RejectsCyclicYamlGraphsAsConversionFailures(string metadata)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var error = await Assert.ThrowsAsync<BoxForgeConversionException>(() =>
            engine.ConvertAsync(new ConversionRequest("cycle", ValidYaml + "\n    " + metadata,
                [TargetPlatform.Android])));
        Assert.That(error!.InnerException, Is.TypeOf<NodeParseException>());
        Assert.That(error.InnerException!.Message, Does.Contain("循环引用"));
    }

    [Test]
    public async Task PreservesOrdinarySharedYamlAnchors()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        string yaml = ValidYaml + "\n    metadata: {first: &shared {note: example}, second: *shared}";
        ConversionBundle bundle = await engine.ConvertAsync(new ConversionRequest("shared", yaml,
            [TargetPlatform.Android]));
        Assert.That(bundle.Artifacts, Has.Count.EqualTo(1));
    }

    [Test]
    public void YamlExpansionBudgetAppliesAcrossAllProxyNodes()
    {
        var yaml = new StringBuilder(ValidYaml).Append("\n    metadata:\n      a0: &a0 [x]");
        for (int index = 1; index <= 14; index++)
            yaml.Append($"\n      a{index}: &a{index} [*a{index - 1}, *a{index - 1}]");
        var parser = new ClashParser();
        Assert.That(parser.Parse(yaml.ToString())!.Proxies, Has.Count.EqualTo(1));
        yaml.Append("\n  - name: second\n    metadata: *a14");
        var error = Assert.Throws<NodeParseException>(() => parser.Parse(yaml.ToString()));
        Assert.That(error!.Message, Does.Contain("100000"));
    }

    [Test]
    public void YamlExpansionBudgetAlsoCountsEmptyProxyMappings()
    {
        string yaml = "proxies:\n  - &empty {}" + string.Concat(Enumerable.Repeat("\n  - *empty", 100_000));
        var error = Assert.Throws<NodeParseException>(() => new ClashParser().Parse(yaml));
        Assert.That(error!.Message, Does.Contain("100000"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void YamlExpansionBudgetAlsoBoundsRepeatedText(bool longKey)
    {
        string text = new('x', 1024 * 1024);
        string shared = longKey ? $"{{'{text}': value}}" : $"{{key: '{text}'}}";
        var yaml = new StringBuilder(ValidYaml).Append("\n    metadata:\n      a0: &shared ").Append(shared);
        for (int index = 1; index <= 16; index++)
            yaml.Append($"\n      a{index}: *shared");
        var error = Assert.Throws<NodeParseException>(() => new ClashParser().Parse(yaml.ToString()));
        Assert.That(error!.Message, Does.Contain("UTF-8 字节"));
    }

    [Test]
    public async Task RejectsExcessiveYamlNestingWithoutTerminatingTheProcess()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        string yaml = ValidYaml + "\n    metadata: " + new string('[', 80) + "x" + new string(']', 80);
        await Assert.ThrowsAsync<BoxForgeConversionException>(() =>
            engine.ConvertAsync(new ConversionRequest("deep", yaml, [TargetPlatform.Android])));
    }

    [Test]
    public async Task StrictGenerationRejectsUnsupportedTransportBeforeBuildingArtifacts()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        const string yaml = """
            proxies:
              - name: unsafe-vless
                type: vless
                server: node.example.com
                port: 443
                uuid: 00000000-0000-4000-8000-000000000001
                network: xhttp
            """;

        BoxForgeConversionException? error = await Assert.ThrowsAsync<BoxForgeConversionException>(
            () => engine.ConvertAsync(new ConversionRequest(
                "unsafe", yaml, [TargetPlatform.Android, TargetPlatform.Linux])));

        Assert.Multiple(() =>
        {
            Assert.That(error!.InnerException?.Message, Does.Contain("VLESS"));
            Assert.That(error.InnerException?.Message, Does.Contain("unsafe-vless"));
            Assert.That(error.InnerException?.Message, Does.Contain("network"));
        });
    }

    [Test]
    public async Task ConvertsSinglePlatformInMemory()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        ConversionBundle bundle = await engine.ConvertAsync(
            new ConversionRequest(
                "single",
                ValidYaml,
                [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(bundle.Name, Is.EqualTo("single"));
            Assert.That(bundle.Artifacts, Has.Count.EqualTo(1));
            Assert.That(
                bundle.Artifacts[0].Platform,
                Is.EqualTo(TargetPlatform.Android));
            Assert.That(bundle.Artifacts[0].Content, Does.Contain("\"outbounds\""));
        });
    }

    [Test]
    public async Task ConvertsEachOfThreePlatformsExactlyOnce()
    {
        RecordingConfigBuilder? recordingBuilder = null;
        using ServiceProvider provider = CreateProvider(_ =>
            recordingBuilder = new RecordingConfigBuilder(
                new SingboxConfigBuilder()));
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        ConversionBundle bundle = await engine.ConvertAsync(
            new ConversionRequest(
                "all",
                ValidYaml,
                [
                    TargetPlatform.Android,
                    TargetPlatform.Linux,
                    TargetPlatform.Windows
                ]));

        Assert.Multiple(() =>
        {
            Assert.That(bundle.Artifacts, Has.Count.EqualTo(3));
            Assert.That(
                recordingBuilder!.Calls,
                Is.EqualTo(new[]
                {
                    TargetPlatform.Android,
                    TargetPlatform.Linux,
                    TargetPlatform.Windows
                }));
        });
    }

    [Test]
    public async Task UsesDeterministicPlatformOrder()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        ConversionBundle bundle = await engine.ConvertAsync(
            new ConversionRequest(
                "ordered",
                ValidYaml,
                [
                    TargetPlatform.Windows,
                    TargetPlatform.Android,
                    TargetPlatform.Linux
                ]));

        Assert.That(
            bundle.Artifacts.Select(artifact => artifact.Platform),
            Is.EqualTo(new[]
            {
                TargetPlatform.Android,
                TargetPlatform.Linux,
                TargetPlatform.Windows
            }));
    }

    [Test]
    public async Task ComputesLowercaseSha256FromUtf8Content()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        ConversionArtifact artifact = (await engine.ConvertAsync(
            new ConversionRequest(
                "hash",
                ValidYaml,
                [TargetPlatform.Linux])))
            .Artifacts.Single();
        string expectedHash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(artifact.Content)));

        Assert.Multiple(() =>
        {
            Assert.That(artifact.Sha256, Is.EqualTo(expectedHash));
            Assert.That(artifact.Sha256, Does.Match("^[0-9a-f]{64}$"));
        });
    }

    [Test]
    public async Task RejectsEmptyName()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        await Assert.ThrowsAsync<ArgumentException>(() => engine.ConvertAsync(
            new ConversionRequest(
                " ",
                ValidYaml,
                [TargetPlatform.Android])));
    }

    [Test]
    public async Task RejectsEmptyYaml()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        await Assert.ThrowsAsync<ArgumentException>(() => engine.ConvertAsync(
            new ConversionRequest(
                "empty-yaml",
                " ",
                [TargetPlatform.Android])));
    }

    [Test]
    public async Task RejectsEmptyPlatformList()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        await Assert.ThrowsAsync<ArgumentException>(() => engine.ConvertAsync(
            new ConversionRequest("empty-platforms", ValidYaml, [])));
    }

    [TestCase(AddressFamilyPolicy.DualStack, "ipv4")]
    [TestCase(AddressFamilyPolicy.DualStack, null)]
    public async Task DuplicateNodeNamesRetainTheTargetValidationErrorContract(AddressFamilyPolicy family, string? secondFamily)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var request = new ConversionRequest("duplicates",
            AddressFamilyYaml("trojan", ("duplicate", "ipv4"), ("duplicate", secondFamily)), [TargetPlatform.Linux])
        { Profile = AddressFamilyProfile(family) };
        var error = await Assert.ThrowsAsync<BoxForgePlatformConversionException>(() => engine.ConvertAsync(request));
        Assert.That(error!.Platform, Is.EqualTo(TargetPlatform.Linux));
        Assert.That(error.InnerException, Is.TypeOf<ConfigValidationException>());
        Assert.That(((ConfigValidationException)error.InnerException!).Diagnostics,
            Has.Some.Matches<ConfigDiagnostic>(diagnostic => diagnostic is { Code: "SB009", Message: "标签重复。" }));
    }

    [Test]
    public async Task TargetDiagnosticsDoNotEchoSensitiveDuplicateNodeNames()
    {
        const string sensitiveName = "sensitive-credential\n]name";
        string quoted = JsonSerializer.Serialize(sensitiveName);
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var error = (await Assert.ThrowsAsync<BoxForgePlatformConversionException>(() => engine.ConvertAsync(
            new ConversionRequest("safe-target", AddressFamilyYaml("trojan", (quoted, "ipv4"), (quoted, "ipv4")), [TargetPlatform.Linux]))))!;
        Assert.That(error.Diagnostics, Has.Some.Matches<ConfigDiagnostic>(item => item is { Code: "SB009", Message: "标签重复。" }));
        Assert.That(JsonSerializer.Serialize(error.Diagnostics), Does.Not.Contain("sensitive"));
        Assert.That(error.Diagnostics.Select(item => item.Path), Is.All.Not.Contains("name"));
    }

    [Test]
    public async Task RejectsDuplicatePlatforms()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        await Assert.ThrowsAsync<ArgumentException>(() => engine.ConvertAsync(
            new ConversionRequest(
                "duplicates",
                ValidYaml,
                [TargetPlatform.Android, TargetPlatform.Android])));
    }

    [Test]
    public async Task RejectsUndefinedPlatform()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        await Assert.ThrowsAsync<ArgumentException>(() => engine.ConvertAsync(
            new ConversionRequest(
                "undefined",
                ValidYaml,
                [(TargetPlatform)999])));
    }

    [TestCase("proxies:\n  - name: [", "SRC001", "source")]
    [TestCase("proxies:\n  - name: sensitive-name\n    type: sensitive-type", "SRC002", "source.proxies[0].type")]
    [TestCase("proxies:\n  - name: sensitive-name\n    type: hysteria2\n    server: node.example.com\n    password: test-only\n    port: sensitive-invalid\n    ports: 443,8443-8444", "SRC002", "source.proxies[0].port")]
    [TestCase("proxies:\n  - name: sensitive-name\n    type: hysteria2\n    server: node.example.com\n    password: test-only\n    port: 99999\n    ports: 443,8443-8444", "SRC002", "source.proxies[0].port")]
    public async Task ConversionErrorsExposeSafeDiagnosticsWithoutChangingTheirCategory(string yaml, string code, string path)
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var error = (await Assert.ThrowsAsync<BoxForgeConversionException>(() => engine.ConvertAsync(
            new ConversionRequest("diagnostics", yaml, [TargetPlatform.Linux]))))!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)), Is.EqualTo(new[] { (code, path) }));
        Assert.That(JsonSerializer.Serialize(error.Diagnostics), Does.Not.Contain("sensitive"));
    }

    [Test]
    public async Task WrapsInvalidYamlInStableConversionException()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();

        BoxForgeConversionException? exception =
            await Assert.ThrowsAsync<BoxForgeConversionException>(() =>
                engine.ConvertAsync(new ConversionRequest(
                    "invalid-yaml",
                    "proxies:\n  - name: [",
                    [TargetPlatform.Android])));

        Assert.That(exception!.InnerException, Is.Not.Null);
    }

    [Test]
    public async Task RejectsDuplicateYamlKeys()
    {
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        const string yaml = """
            proxies:
              - name: duplicate-key
                type: ss
                server: first.example.com
                server: second.example.com
                port: 443
                cipher: aes-128-gcm
                password: test-only
            """;

        BoxForgeConversionException? exception =
            await Assert.ThrowsAsync<BoxForgeConversionException>(() =>
                engine.ConvertAsync(new ConversionRequest(
                    "duplicate-key",
                    yaml,
                    [TargetPlatform.Android])));

        Assert.That(exception!.InnerException, Is.Not.Null);
    }

    [TestCase(TargetPlatform.Android, false, false)]
    [TestCase(TargetPlatform.Android, true, false)]
    [TestCase(TargetPlatform.Linux, false, false)]
    [TestCase(TargetPlatform.Linux, false, true)]
    [TestCase(TargetPlatform.Linux, true, false)]
    public async Task PlatformReservedNamesAlwaysReportTheConflictingPlatformAfterOneSourceParse(
        TargetPlatform conflictingPlatform, bool singlePlatform, bool reversedOrder)
    {
        var parser = new CountingParser();
        RecordingConfigBuilder? recording = null;
        using ServiceProvider provider = CreateProvider(
            _ => recording = new RecordingConfigBuilder(new SingboxConfigBuilder()), parser);
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var overlay = new JsonObject
        {
            ["platforms"] = new JsonObject
            {
                [conflictingPlatform.ToString()] = JsonNode.Parse("""
                    {"route":{"services":{"patch":[{"id":"ai","name":"test"}]}}}
                    """)
            }
        };
        TargetPlatform[] platforms = singlePlatform ? [conflictingPlatform]
            : reversedOrder ? [TargetPlatform.Windows, TargetPlatform.Linux, TargetPlatform.Android]
            : [TargetPlatform.Android, TargetPlatform.Linux, TargetPlatform.Windows];
        var request = new ConversionRequest("platform-name-binding", ValidYaml, platforms) { Profile = overlay };
        var error = await Assert.ThrowsAsync<BoxForgePlatformConversionException>(() => engine.ConvertAsync(request));
        Assert.Multiple(() =>
        {
            Assert.That(parser.Calls, Is.EqualTo(1));
            Assert.That(error!.Platform, Is.EqualTo(conflictingPlatform));
            Assert.That(error.InnerException, Is.TypeOf<ConfigValidationException>());
            Assert.That(error.Diagnostics, Is.EqualTo(new[]
            {
                new ConfigDiagnostic("IR009", "plan.nodes[0].name", "节点名称与保留名称冲突。")
            }));
            Assert.That(JsonSerializer.Serialize(error.Diagnostics), Does.Not.Contain("test"));
            Assert.That(recording!.Calls, Is.EqualTo(singlePlatform || conflictingPlatform == TargetPlatform.Android
                ? Array.Empty<TargetPlatform>() : new[] { TargetPlatform.Android }));
        });
    }

    [Test]
    public async Task PlatformFailureDoesNotReturnPartialBundle()
    {
        RecordingConfigBuilder? recordingBuilder = null;
        using ServiceProvider provider = CreateProvider(_ =>
            recordingBuilder = new RecordingConfigBuilder(
                new SingboxConfigBuilder(),
                TargetPlatform.Linux));
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        ConversionBundle? bundle = null;

        BoxForgePlatformConversionException? exception =
            await Assert.ThrowsAsync<BoxForgePlatformConversionException>(async () =>
            bundle = await engine.ConvertAsync(new ConversionRequest(
                "failure",
                ValidYaml,
                [
                    TargetPlatform.Android,
                    TargetPlatform.Linux,
                    TargetPlatform.Windows
                ])));

        Assert.Multiple(() =>
        {
            Assert.That(bundle, Is.Null);
            Assert.That(
                exception!.Platform,
                Is.EqualTo(TargetPlatform.Linux));
            Assert.That(
                exception.InnerException,
                Is.TypeOf<ConfigValidationException>());
            Assert.That(
                recordingBuilder!.Calls,
                Is.EqualTo(new[]
                {
                    TargetPlatform.Android,
                    TargetPlatform.Linux
                }));
        });
    }

    [Test]
    public async Task PlanFailurePreservesStructuredDiagnosticsAndStopsPlatformGeneration()
    {
        InvalidPlanConfigBuilder? recording = null;
        using ServiceProvider provider = CreateProvider(_ =>
            recording = new InvalidPlanConfigBuilder(new SingboxConfigBuilder()));
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        ConversionBundle? bundle = null;
        var error = (await Assert.ThrowsAsync<BoxForgePlatformConversionException>(async () =>
            bundle = await engine.ConvertAsync(new ConversionRequest("plan-failure", ValidYaml,
                [TargetPlatform.Android, TargetPlatform.Linux, TargetPlatform.Windows]))))!;
        Assert.That(error.InnerException, Is.TypeOf<ConfigValidationException>());
        var diagnostics = ((ConfigValidationException)error.InnerException!).Diagnostics;
        Assert.Multiple(() =>
        {
            Assert.That(bundle, Is.Null);
            Assert.That(error.Platform, Is.EqualTo(TargetPlatform.Linux));
            Assert.That(recording!.Calls, Is.EqualTo(new[] { TargetPlatform.Android, TargetPlatform.Linux }));
            Assert.That(diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Path)), Is.EqualTo(new[]
            {
                ("IR004", "plan.dns.tailscale_enabled"),
                ("IR004", "plan.route.tailscale_enabled")
            }));
        });
    }

    [TestCase("proxies: null", "proxies")]
    [TestCase("proxies: [null]", "proxies[0]")]
    public async Task RejectsNullProxyStructuresWithNodeDiagnostics(string yaml, string location)
    {
        var error = Assert.Throws<NodeParseException>(() => new ClashParser().Parse(yaml));
        Assert.That(error!.Message, Does.Contain(location).And.Contain("null"));
        using ServiceProvider provider = CreateProvider();
        var engine = provider.GetRequiredService<IBoxForgeEngine>();
        var wrapped = await Assert.ThrowsAsync<BoxForgeConversionException>(() => engine.ConvertAsync(
            new ConversionRequest("invalid", yaml, [TargetPlatform.Android])));
        Assert.That(wrapped!.InnerException, Is.TypeOf<NodeParseException>());
    }

    [Test]
    public async Task ConcurrentParserInstancesKeepAliasesAndFailuresLocalToEachDocument()
    {
        ClashParser[] parsers = [new(), new(), new(), new()];
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task[] tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            await start.Task;
            ClashParser parser = parsers[worker % parsers.Length];
            for (int iteration = 0; iteration < 24; iteration++)
            {
                string marker = $"document-{worker}-{iteration}";
                string yaml = $$"""
                    proxies:
                      - name: {{marker}}
                        metadata:
                          first: &shared {marker: {{marker}}}
                          second: *shared
                    """;
                Assert.That(() => parser.Parse(yaml + "\n    name: duplicate"),
                    Throws.InstanceOf<YamlException>().With.Message.Contains("duplicate key"));
                Assert.That(() => parser.Parse("proxies:\n  - name: orphan\n    metadata: *shared"),
                    Throws.InstanceOf<YamlException>());

                var config = parser.Parse(yaml)!;
                var node = config.Proxies.Single();
                var metadata = (ClashObject)node.GetValue("metadata")!;
                Assert.Multiple(() =>
                {
                    Assert.That(node.Name, Is.EqualTo(marker));
                    Assert.That(((ClashObject)metadata.GetValue("first")!).GetValue("marker"), Is.EqualTo(marker));
                    Assert.That(((ClashObject)metadata.GetValue("second")!).GetValue("marker"), Is.EqualTo(marker));
                });
            }
        })).ToArray();
        start.SetResult();
        await Task.WhenAll(tasks);
    }

    private static JsonObject AddressFamilyProfile(AddressFamilyPolicy family) => JsonSerializer.SerializeToNode(new
    {
        platforms = new
        {
            Android = new { dns = new { address_family = family.ToString() } },
            Linux = new { dns = new { address_family = family.ToString() } },
            Windows = new { dns = new { address_family = family.ToString() } }
        }
    })!.AsObject();

    private static string AddressFamilyYaml(string protocol, params (string Name, string? Family)[] nodes) =>
        "proxies:\n" + string.Concat(nodes.Select(node =>
            $"  - name: {node.Name}\n    type: {protocol}\n    server: node.example.com\n    port: 443\n"
            + (protocol == "vless" ? "    uuid: 00000000-0000-4000-8000-000000000001\n" : "    password: test-only\n")
            + (protocol == "tuic" ? "    uuid: 00000000-0000-4000-8000-000000000001\n" : "")
            + (protocol == "ss" ? "    cipher: aes-128-gcm\n" : "")
            + (node.Family is null ? "" : $"    ip-version: {node.Family}\n")));

    private static ServiceProvider CreateProvider(
        Func<IServiceProvider, ISingboxConfigBuilder>? configBuilderFactory = null,
        IClashParser? parser = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBoxForgeCore(configuration);

        if (configBuilderFactory != null)
        {
            services.RemoveAll<ISingboxConfigBuilder>();
            services.AddSingleton(configBuilderFactory);
        }

        if (parser is not null)
        {
            services.RemoveAll<IClashParser>();
            services.AddSingleton(parser);
        }

        return services.BuildServiceProvider();
    }

    private sealed class CountingParser : IClashParser
    {
        public int Calls { get; private set; }
        public ClashConfig? Parse(string yamlContent)
        {
            Calls++;
            return new ClashParser().Parse(yamlContent);
        }
    }

    internal sealed class InvalidPlanConfigBuilder(SingboxConfigBuilder inner) : ISingboxConfigBuilder
    {
        public List<TargetPlatform> Calls { get; } = [];

        public SingboxConfig Build(ConfigurationPlan plan, string? cacheId)
        {
            Calls.Add(plan.Platform);
            if (plan.Platform == TargetPlatform.Linux)
            {
                plan = plan with { TailscaleEndpointEnabled = false };
                plan.Validate();
            }
            return inner.Build(plan, cacheId);
        }
    }

    private sealed class RecordingConfigBuilder(
        ISingboxConfigBuilder inner,
        TargetPlatform? failingPlatform = null) : ISingboxConfigBuilder
    {
        public List<TargetPlatform> Calls { get; } = [];
        public List<SingboxConfig> Configurations { get; } = [];

        public SingboxConfig Build(ConfigurationPlan plan, string? cacheId)
        {
            Calls.Add(plan.Platform);
            if (plan.Platform == failingPlatform)
            {
                throw new ConfigValidationException([
                    new ConfigDiagnostic("TEST", "outbounds", $"模拟 {plan.Platform} 校验失败。")]);
            }

            SingboxConfig config = inner.Build(plan, cacheId);
            Configurations.Add(config);
            return config;
        }
    }
}
