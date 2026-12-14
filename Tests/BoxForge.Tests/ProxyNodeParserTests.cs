using System.Collections;
using System.Globalization;
using System.Text;
using BoxForge.Converters;
using BoxForge.Exceptions;
using BoxForge.Configuration;
using BoxForge.Models;
using BoxForge.Models.Clash;
using BoxForge.Models.Singbox;
using BoxForge.Services;
using BoxForge.Builders;
using BoxForge.Models.Intermediate;

namespace BoxForge.Tests;

[TestFixture]
public sealed class ProxyNodeParserTests
{
    private const string RealityPublicKey =
        "jNXHt1yRo0vDuchQlIP6Z0ZvjT3KtzVI-T4E7RoLJS0";

    [TestCase(TargetPlatform.Android, false)]
    [TestCase(TargetPlatform.Linux, false)]
    [TestCase(TargetPlatform.Windows, false)]
    [TestCase(TargetPlatform.Android, true)]
    [TestCase(TargetPlatform.Linux, true)]
    [TestCase(TargetPlatform.Windows, true)]
    public void IrTuningPreservesExplicitSettingsWithoutOverwritingSource(TargetPlatform platform, bool explicitConnection)
    {
        ProxyNode[] nodes =
        [
            ParseVless(CreateNode("vless", new Hashtable { ["uuid"] = "test-only" })),
            ParseTrojan(CreateNode("trojan", new Hashtable { ["password"] = "test-only" })),
            ParseAnyTls(CreateNode("anytls", new Hashtable { ["password"] = "test-only" })),
            ParseShadowsocks(CreateNode("ss", new Hashtable { ["password"] = "test-only", ["cipher"] = "aes-128-gcm" })),
            ParseHysteria2(CreateNode("hysteria2", new Hashtable { ["password"] = "test-only" })),
            ParseHysteria2(CreateNode("hysteria2", new Hashtable { ["password"] = "test-only", ["hop_interval"] = "20" })),
            ParseHysteria2(CreateNode("hysteria2", new Hashtable { ["password"] = "test-only", ["hop_interval"] = "15-30", ["bbr_profile"] = "conservative" })),
            ParseHysteria2(CreateNode("hysteria2", new Hashtable { ["password"] = "test-only", ["up"] = 100 })),
            ParseHysteria2(CreateNode("hysteria2", new Hashtable { ["password"] = "test-only", ["up"] = 0 }))
        ];
        var profile = BoxForgeProfile.Default.Resolve(platform).Settings;
        foreach (ProxyNode original in nodes)
        {
            ProxyNode source = explicitConnection
                ? original with { Connection = new ConnectionSettings("9s", "2m", "15s") } : original;
            ProxyNode tuned = OutboundTuningPolicy.Apply(source, profile);
            Assert.That(tuned.Connection.ConnectTimeout, Is.EqualTo(explicitConnection ? "9s" : profile.ConnectTimeout));
            Assert.That(tuned.Connection.TcpKeepAlive, Is.EqualTo(explicitConnection ? "2m" : profile.TcpKeepAlive));
            Assert.That(tuned.Connection.TcpKeepAliveInterval, Is.EqualTo(explicitConnection ? "15s" : profile.TcpKeepAliveInterval));
            Assert.That(tuned, Is.Not.SameAs(source));
            Assert.That(source.Connection.ConnectTimeout, Is.EqualTo(explicitConnection ? "9s" : null));
            if (source is Hysteria2Node hysteria2)
            {
                var effective = (Hysteria2Node)tuned;
                Assert.That(effective.HopInterval, Is.EqualTo(hysteria2.HopInterval));
                Assert.That(effective.BbrProfile, Is.EqualTo(hysteria2.BbrProfile));
                Assert.That(hysteria2.TuningHopInterval, Is.Null);
                Assert.That(hysteria2.TuningBbrProfile, Is.Null);
            }
            Assert.That(SerializeOutbound(SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(tuned, profile))),
                Is.EqualTo(SerializeOutbound(SingboxNodeEmitter.Emit(tuned))), "Applying tuning twice must be idempotent.");
        }
    }

    [Test]
    public void ShadowsocksChecksCipherAndEvery2022KeyWithoutLoggingSecrets()
    {
        string shortKey = System.Convert.ToBase64String(new byte[16]);
        string longKey = System.Convert.ToBase64String(new byte[32]);
        const string aes = "2022-blake3-aes-128-gcm";
        const string chacha = "2022-blake3-chacha20-poly1305";
        ShadowsocksNode Parse(string method, string password) => ParseShadowsocks(
            CreateNode("ss", new Hashtable { ["method"] = method, ["password"] = password }));
        Assert.That(Parse(aes, shortKey + ":" + shortKey).Password, Is.EqualTo(shortKey + ":" + shortKey));
        Assert.That(Parse(chacha, longKey).Password, Is.EqualTo(longKey));
        foreach (var (method, password) in new[] { ("unknown", "test-only"), (aes, "test-only"), (aes, shortKey + ":"),
            (aes, shortKey + ":" + longKey), (aes, " " + shortKey), (chacha, longKey + ":" + longKey),
            ("2022-blake3-aes-256-gcm", shortKey) })
        {
            var error = Assert.Throws<NodeParseException>(() => Parse(method, password))!;
            Assert.That(error.Diagnostics.Single().Path, Is.EqualTo(method == "unknown" ? "source.method" : "source.password"));
            Assert.That(error.Message, Does.Not.Contain(password));
        }
    }

    [TestCase("ss", "cipher")]
    [TestCase("shadowsocks", "method")]
    public void ShadowsocksPreservesCipherAliasAndRawPassword(string protocol, string cipherField)
    {
        ShadowsocksNode node = ParseShadowsocks(CreateNode(protocol, new Hashtable
        {
            [cipherField] = " aes-128-gcm ",
            ["password"] = " test-only "
        }));
        Assert.That(node.Cipher, Is.EqualTo("aes-128-gcm"));
        Assert.That(SingboxNodeEmitter.Emit(node).Password, Is.EqualTo(" test-only "));
        Assert.That(node, Is.TypeOf<ShadowsocksNode>());
    }

    [TestCase("omitted", "omitted", 1)]
    [TestCase("null", "null", 1)]
    [TestCase("false", "2", 2)]
    [TestCase("true", "omitted", 1)]
    [TestCase("true", "null", 1)]
    [TestCase("true", "0", 1)]
    [TestCase("true", "1", 1)]
    [TestCase("true", "2", 2)]
    public void ShadowsocksPreservesEffectiveWireVersion(string enabledInput, string versionInput, int expected)
    {
        bool? enabled = enabledInput == "true" ? true : enabledInput == "false" ? false : null;
        var fields = new Hashtable { ["cipher"] = "aes-128-gcm", ["password"] = "test-only" };
        if (enabledInput != "omitted") fields["udp_over_tcp"] = enabled;
        if (versionInput != "omitted") fields["udp_over_tcp_version"] = versionInput == "null" ? null : versionInput;
        ShadowsocksNode node = ParseShadowsocks(CreateNode("ss", fields));
        Assert.That(node.UdpOverTcpEnabled, Is.EqualTo(enabled));
        Assert.That((int)node.UdpOverTcpVersion, Is.EqualTo(expected));
        var emitted = SingboxNodeEmitter.Emit(node);
        if (enabled == true)
            Assert.That(emitted.UdpOverTcp!.Version, Is.EqualTo(expected));
        else
            Assert.That(emitted.UdpOverTcp, Is.Null);
    }

    [TestCase("plugin-opts", "http", "omitted")]
    [TestCase("plugin-opts", "tls", "null")]
    [TestCase("plugin_opts", "http", "custom")]
    [TestCase("plugin_opts", "tls", "custom")]
    public void ShadowsocksIrKeepsStructuredPluginValuesUntilEmission(string parent, string mode, string hostInput)
    {
        var options = new Hashtable { ["mode"] = mode };
        if (hostInput != "omitted") options["host"] = hostInput == "null" ? null : "a;b=c\\d";
        ShadowsocksNode node = ParseShadowsocks(CreateNode("ss", new Hashtable
        {
            ["cipher"] = "aes-128-gcm",
            ["password"] = "test-only",
            ["plugin"] = "obfs",
            [parent] = options
        }));
        ShadowsocksObfs plugin = node.Plugin!;
        Assert.That(plugin.Host, Is.EqualTo(hostInput == "custom" ? "a;b=c\\d" : "bing.com"));
        var emitted = SingboxNodeEmitter.Emit(node);
        Assert.That(emitted.Plugin, Is.EqualTo("obfs-local"));
        Assert.That(emitted.PluginOpts, Is.EqualTo($"obfs={mode};obfs-host="
            + (hostInput == "custom" ? "a\\;b\\=c\\\\d" : "bing.com")));
        Assert.That(node.Plugin!.Host, Is.EqualTo(hostInput == "custom" ? "a;b=c\\d" : "bing.com"));
    }

    [TestCase("omitted")]
    [TestCase("null")]
    [TestCase("")]
    public void ShadowsocksOmitsDisabledPlugin(string input)
    {
        var fields = new Hashtable { ["cipher"] = "aes-128-gcm", ["password"] = "test-only" };
        if (input != "omitted") fields["plugin"] = input == "null" ? null : input;
        ShadowsocksNode node = ParseShadowsocks(CreateNode("ss", fields));
        Assert.That(node.Plugin, Is.Null);
        Assert.That(SingboxNodeEmitter.Emit(node).PluginOpts, Is.Null);
    }

    [Test]
    public void ShadowsocksEmitterRejectsUnsafeOrUninterpretedIr()
    {
        ShadowsocksNode node = ParseShadowsocks(CreateNode("ss", new Hashtable
        {
            ["cipher"] = "aes-128-gcm",
            ["password"] = "test-only",
            ["plugin"] = "obfs",
            ["plugin-opts"] = new Hashtable { ["mode"] = "http" }
        }));
        var plugin = node.Plugin!;
        ShadowsocksNode[] invalidNodes =
        [
            node with { Port = 0 },
            node with { Password = "" },
            node with { Cipher = "" },
            node with { UdpOverTcpVersion = (ShadowsocksUotVersion)0 },
            node with { Plugin = plugin with { Host = " " } },
            node with { Plugin = plugin with { Host = "x\ny=1" } },
            node with { Plugin = plugin with { Mode = (ShadowsocksObfsMode)999 } }
        ];
        foreach (ShadowsocksNode invalid in invalidNodes)
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(invalid));
    }

    [Test]
    public void ShadowsocksPreservesSourceDiagnosticOrder()
    {
        var options = new Hashtable { ["mode"] = "bad", ["host"] = "bad\nhost" };
        var fields = new Hashtable
        {
            ["port"] = 0,
            ["cipher"] = "",
            ["password"] = "",
            ["udp_over_tcp"] = "bad",
            ["plugin"] = "obfs",
            ["plugin_opts"] = options
        };
        (Hashtable Target, string Field, object Value, string Error)[] fixes =
        [
            (fields, "port", 443, "端口格式无效: port"),
            (fields, "cipher", "aes-128-gcm", "缺失加密方式 (cipher 或 method)"),
            (fields, "password", "test-only", "缺失必填字段或为空: password"),
            (fields, "udp_over_tcp", true, "字段 'udp_over_tcp' 必须是 true 或 false"),
            (options, "host", "bing.com", "字段 'plugin-opts.host'"),
            (options, "mode", "http", "字段 'plugin-opts.mode'")
        ];
        foreach (var fix in fixes)
        {
            var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("ss", fields)))!;

            Assert.That(result.Message,
                Does.StartWith("Shadowsocks 节点 'test-node' 解析失败 -> ").And.Contain(fix.Error));
            fix.Target[fix.Field] = fix.Value;
        }
        Assert.That(ParseAndEmit(CreateNode("ss", fields)), Is.InstanceOf<ProxyOutbound>());
    }

    [TestCase("omitted", "443")]
    [TestCase("null", "443")]
    [TestCase(" ", "443")]
    [TestCase("443", "443")]
    [TestCase("443-443", "443:443")]
    [TestCase("443,8443", "443:443,8443:8443")]
    [TestCase("443,8443-8444", "443:443,8443:8444")]
    [TestCase("443-444,8443", "443:444,8443:8443")]
    [TestCase("1,65535,1", "1:1,65535:65535,1:1")]
    public void Hysteria2IrPreservesPortPrecedenceAndOutputShape(string input, string expected)
    {
        bool fallback = input is "omitted" or "null" or " ";
        var fields = new Hashtable { ["password"] = "test-only", ["port"] = fallback ? 443 : 0 };
        if (input != "omitted") fields["ports"] = input == "null" ? null : input;
        Hysteria2Node node = ParseHysteria2(CreateNode("hysteria2", fields));
        Hysteria2Outbound outbound = SingboxNodeEmitter.Emit(node);
        if (expected == "443")
        {
            Assert.That(node.Ports[0].End, Is.Null);
            Assert.That(outbound.ServerPort, Is.EqualTo(443));
            Assert.That(outbound.ServerPorts, Is.Null);
        }
        else
        {
            Assert.That(outbound.ServerPort, Is.Null);
            Assert.That(outbound.ServerPorts, Is.EqualTo(expected.Split(',')));
            outbound.ServerPorts!.Clear();
            Assert.That(SingboxNodeEmitter.Emit(node).ServerPorts, Is.EqualTo(expected.Split(',')));
        }
    }

    [TestCase(false, null)]
    [TestCase(true, null)]
    [TestCase(true, 0)]
    [TestCase(true, 1)]
    [TestCase(true, 65535)]
    [TestCase(true, "443")]
    public void Hysteria2HoppingKeepsOptionalPortAndZeroCompatibility(bool provided, object? port)
    {
        var fields = new Hashtable
        {
            ["name"] = "test-node",
            ["type"] = "hysteria2",
            ["server"] = "node.example.com",
            ["password"] = "test-only",
            ["ports"] = "443,8443-8444"
        };
        if (provided) fields["port"] = port;
        Hysteria2Outbound outbound = SingboxNodeEmitter.Emit(ParseHysteria2(new ClashProxyNode(fields)));
        Assert.That(outbound.ServerPort, Is.Null);
        Assert.That(outbound.ServerPorts, Is.EqualTo(new[] { "443:443", "8443:8444" }));
    }

    [Test]
    public void Hysteria2HoppingRejectsMalformedOrOutOfRangePort(
        [Values("443", "443,8443-8444")] string ports,
        [Values("invalid", "", " ", -1, 65536, 99999, "2147483648", 443.5, false)] object port)
    {
        var error = Assert.Throws<NodeParseException>(() => ParseHysteria2(CreateNode("hysteria2", new Hashtable
        {
            ["password"] = "test-only",
            ["ports"] = ports,
            ["port"] = port
        })))!;
        Assert.That(error.Diagnostics.Select(item => (item.Code, item.Path)),
            Is.EqualTo(new[] { ("SRC002", "source.port") }));
    }

    [TestCase("omitted", null, null)]
    [TestCase("null", null, null)]
    [TestCase("", 30L, null)]
    [TestCase("20", 20L, null)]
    [TestCase("0", 30L, null)]
    [TestCase("30-15", 15L, 30L)]
    [TestCase("2-3", 5L, 5L)]
    [TestCase("0-10", 30L, 30L)]
    [TestCase("10-0", 30L, 30L)]
    public void Hysteria2PreservesFixedAndRangedHopIntervals(string input, long? minimum, long? maximum)
    {
        var fields = new Hashtable { ["password"] = "test-only" };
        if (input != "omitted") fields["hop_interval"] = input == "null" ? null : input;
        Hysteria2Node node = ParseHysteria2(CreateNode("hysteria2", fields));
        Assert.That(node.HopInterval?.MinimumSeconds, Is.EqualTo(minimum));
        Assert.That(node.HopInterval?.MaximumSeconds, Is.EqualTo(maximum));
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            var tuned = (Hysteria2Outbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(node, BoxForgeProfile.Default.Resolve(platform).Settings));
            Assert.That(tuned.HopInterval, Is.EqualTo(minimum is null ? "30s" : minimum + "s"));
            Assert.That(tuned.HopIntervalMax, Is.EqualTo(minimum is null ? "60s" : maximum is null ? null : maximum + "s"));
        }
    }

    [TestCase("omitted", null)]
    [TestCase("null", null)]
    [TestCase("0", 0)]
    [TestCase("125000 Bps", 1)]
    public void Hysteria2PreservesBandwidthAndTuningPriority(string input, int? expected)
    {
        var fields = new Hashtable { ["password"] = "test-only" };
        if (input != "omitted") fields["up"] = input == "null" ? null : input;
        Hysteria2Node node = ParseHysteria2(CreateNode("hysteria2", fields));
        Assert.That(node.UploadMegabitsPerSecond, Is.EqualTo(expected));
        Assert.That(node.BbrProfile, Is.Null);
        var tuned = (Hysteria2Outbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(node, BoxForgeProfile.Default.Resolve(TargetPlatform.Linux).Settings));
        Assert.That(tuned.UpMbps, Is.EqualTo(expected));
        Assert.That(tuned.BbrProfile, Is.EqualTo(expected > 0 ? null : "standard"));
    }

    [TestCase(0)]
    [TestCase(600)]
    public void Hysteria2IrKeepsGeckoPacketSizeAliasesAndZeroDefault(int minimum)
    {
        Hysteria2Node node = ParseHysteria2(CreateNode("hysteria2", new Hashtable
        {
            ["password"] = "test-only",
            ["obfs"] = "gecko",
            ["obfs-password"] = " obfs-test-only ",
            ["obfs_min_packet_size"] = minimum,
            ["obfs_max_packet_size"] = 0
        }));
        var obfs = node.Obfuscation!;
        Assert.That(obfs.Kind, Is.EqualTo(Hysteria2ObfuscationKind.Gecko));
        Assert.That(obfs.MinimumPacketSize.Value, Is.EqualTo(minimum == 0 ? null : (int?)minimum));
        Assert.That(obfs.MinimumPacketSize.IsSpecified, Is.True);
        Assert.That(obfs.MaximumPacketSize.Value, Is.Null);
        Assert.That(obfs.MaximumPacketSize.IsSpecified, Is.True);
        Assert.That(SingboxNodeEmitter.Emit(node).Obfs!.Password, Is.EqualTo(" obfs-test-only "));
    }

    [Test]
    public void Hysteria2EmitterRejectsContradictoryIr()
    {
        Hysteria2Node node = ParseHysteria2(CreateNode("hysteria2", new Hashtable
        {
            ["password"] = "test-only",
            ["obfs"] = "gecko",
            ["obfs-password"] = "test-only"
        }));
        Hysteria2Node[] invalidNodes =
        [
            node with { Tls = null! },
            node with { TlsEnabled = node.TlsEnabled with { Value = false } },
            node with { TlsEnabled = node.TlsEnabled with { IsSpecified = true, Value = null } },
            node with { Tls = node.Tls with { ClientFingerprint = "chrome" } },
            node with { Ports = [] },
            node with { Ports = [new(0, null)] },
            node with { Ports = [new(444, 443)] },
            node with { UploadMegabitsPerSecond = -1 },
            node with { HopInterval = new(4, null) },
            node with { HopInterval = new(20, 10) },
            node with { HopInterval = new(9223372037L, null) },
            node with { BbrProfile = (Hysteria2BbrProfile)999 },
            node with { Obfuscation = node.Obfuscation! with { Password = "" } },
            node with
            {
                Obfuscation = node.Obfuscation! with
                {
                    MinimumPacketSize = node.Obfuscation!.MinimumPacketSize with { Value = 1201 }
                }
            },
            node with
            {
                Obfuscation = node.Obfuscation! with
                {
                    Kind = Hysteria2ObfuscationKind.Salamander,
                    MinimumPacketSize = node.Obfuscation!.MinimumPacketSize with { IsSpecified = true }
                }
            }
        ];
        foreach (Hysteria2Node invalid in invalidNodes)
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(invalid));
    }

    [Test]
    public void Hysteria2PreservesSourceDiagnosticOrder()
    {
        var fields = new Hashtable
        {
            ["password"] = "",
            ["ports"] = "0",
            ["obfs"] = "gecko",
            ["obfs-password"] = "",
            ["obfs_min_packet_size"] = -1,
            ["obfs_max_packet_size"] = 2049,
            ["hop_interval"] = "bad",
            ["bbr_profile"] = "bad",
            ["up"] = "bad",
            ["down"] = "bad",
            ["skip-cert-verify"] = "bad"
        };
        (string Field, object Value, string Error)[] fixes =
        [
            ("ports", "4000-4001", "ports 包含无效端口"),
            ("obfs_min_packet_size", 0, "字段 'obfs_min_packet_size'"),
            ("obfs_max_packet_size", 1200, "字段 'obfs_max_packet_size'"),
            ("obfs-password", "test-only", "字段 'obfs-password'"),
            ("hop_interval", "20", "字段 'hop-interval'"),
            ("bbr_profile", "aggressive", "字段 'bbr_profile'"),
            ("up", 100, "字段 'up'"),
            ("down", 80, "字段 'down'"),
            ("password", "test-only", "缺失必填字段或为空: password"),
            ("skip-cert-verify", false, "字段 'skip-cert-verify'")
        ];
        foreach (var fix in fixes)
        {
            var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("hysteria2", fields)))!;

            Assert.That(result.Message,
                Does.StartWith("Hysteria2 节点 'test-node' 解析失败 -> ").And.Contain(fix.Error));
            fields[fix.Field] = fix.Value;
        }
        Assert.That(ParseAndEmit(CreateNode("hysteria2", fields)), Is.InstanceOf<ProxyOutbound>());
    }

    [Test]
    public void EmittingHysteria2ForMultiplePlatformsDoesNotMutatePortsOrTls()
    {
        Hysteria2Node node = ParseHysteria2(CreateNode("hysteria2", new Hashtable
        {
            ["password"] = " test-only ",
            ["ports"] = "443-444,8443",
            ["hop_interval"] = "20",
            ["bbr_profile"] = "aggressive",
            ["alpn"] = new[] { "h3" }
        }));
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            var outbound = (Hysteria2Outbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(node, BoxForgeProfile.Default.Resolve(platform).Settings));
            Assert.That(outbound.ServerPorts, Is.EqualTo(new[] { "443:444", "8443:8443" }));
            Assert.That(outbound.HopInterval, Is.EqualTo("20s"));
            Assert.That(outbound.HopIntervalMax, Is.Null);
            Assert.That(outbound.BbrProfile, Is.EqualTo("aggressive"));
            Assert.That(outbound.Password, Is.EqualTo(" test-only "));
            Assert.That(outbound.Tls!.Alpn, Is.EqualTo(new[] { "h3" }));
            outbound.ServerPorts!.Clear();
            outbound.Tls.Alpn!.Clear();
        }
        Assert.That(node.Ports, Has.Count.EqualTo(2));
        Assert.That(node.Tls.ApplicationProtocols, Is.EqualTo(new[] { "h3" }));
    }

    [TestCase("idle-session-timeout", "30", "30s")]
    [TestCase("idle_session_timeout", "45s", "45s")]
    [TestCase("idle-timeout", ".5s", ".5s")]
    [TestCase("idle_timeout", "1μs", "1μs")]
    [TestCase("idle-session-check-interval", "30", "30s")]
    [TestCase("idle_session_check_interval", "250ms", "250ms")]
    public void AnyTlsParsesSessionDurationAliases(string field, string value, string expected)
    {
        AnyTlsNode node = ParseAnyTls(CreateNode("anytls", new Hashtable
        {
            ["password"] = "test-only",
            [field] = value
        }));
        bool isInterval = field.Contains("check", StringComparison.Ordinal);
        string? duration = isInterval ? node.IdleCheckInterval : node.IdleTimeout;
        Assert.That(duration, Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AnyTlsOmitsAbsentAndNullSessionFields(bool explicitNull)
    {
        var fields = new Hashtable { ["password"] = "test-only" };
        if (explicitNull)
        {
            fields["idle_timeout"] = null;
            fields["idle_session_check_interval"] = null;
            fields["min_idle_session"] = null;
            fields["client_metadata"] = null;
        }
        AnyTlsNode node = ParseAnyTls(CreateNode("anytls", fields));
        Assert.Multiple(() =>
        {
            Assert.That(node.IdleTimeout, Is.Null);
            Assert.That(node.IdleCheckInterval, Is.Null);
            Assert.That(node.MinimumIdleSessions, Is.Null);
            Assert.That(node.ClientMetadata, Is.Null);
        });
        string json = SerializeOutbound(SingboxNodeEmitter.Emit(node));
        Assert.That(json, Does.Not.Contain("idle_session").And.Not.Contain("client_metadata"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AnyTlsIrKeepsProtocolTlsDefaultDistinctFromExplicitTls(bool explicitTls)
    {
        var fields = new Hashtable { ["password"] = "test-only" };
        if (explicitTls) fields["tls"] = true;
        AnyTlsNode node = ParseAnyTls(CreateNode("anytls", fields));
        Assert.That(node.TlsEnabled.IsSpecified, Is.EqualTo(explicitTls));
        Assert.That(node.TlsEnabled.Value, Is.EqualTo(explicitTls ? true : (bool?)null));
        Assert.That(SingboxNodeEmitter.Emit(node).Tls!.Enabled, Is.True);
    }

    [TestCase(65479, true)]
    [TestCase(65480, false)]
    public void AnyTlsMetadataKeepsItsUtf8FrameBoundary(int bytes, bool accepted)
    {
        string metadata = new string('中', 21826) + new string('x', bytes - 65478);
        ClashProxyNode source = CreateNode("anytls", new Hashtable
        {
            ["password"] = "test-only",
            ["client_metadata"] = metadata
        });
        if (!accepted)
            Assert.Throws<NodeParseException>(() => ParseAndEmit(source));
        else
            Assert.That(Encoding.UTF8.GetByteCount(((AnyTlsOutbound)ParseAndEmit(source)).ClientMetadata!), Is.EqualTo(bytes));
    }

    [Test]
    public void AnyTlsEmitterRejectsInconsistentOrUnsafeIr()
    {
        AnyTlsNode node = ParseAnyTls(CreateNode("anytls", new Hashtable { ["password"] = "test-only" }));
        AnyTlsNode[] invalidNodes =
        [
            node with { Tls = null! },
            node with { TlsEnabled = node.TlsEnabled with { Value = false } },
            node with { TlsEnabled = node.TlsEnabled with { IsSpecified = true, Value = null } },
            node with { MinimumIdleSessions = -1 },
            node with { IdleTimeout = "0s" },
            node with { IdleCheckInterval = "2562048h" },
            node with { ClientMetadata = "x\nv=1" },
            node with { ClientMetadata = new string('x', 65480) },
            node with
            {
                Tls = node.Tls with
                {
                    Reality = new RealitySettings(
                        RealityPublicKey,
                        "00")
                }
            }
        ];
        foreach (AnyTlsNode invalid in invalidNodes)
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(invalid));
    }

    [Test]
    public void AnyTlsPreservesDiagnosticOrderAcrossSessionMetadataAndTlsFailures()
    {
        var fields = new Hashtable
        {
            ["port"] = 0,
            ["password"] = "",
            ["idle_timeout"] = "0s",
            ["idle_session_check_interval"] = "0s",
            ["min_idle_session"] = -1,
            ["client_metadata"] = "x\nv=1",
            ["client-fingerprint"] = "random"
        };
        (string Field, object Value, string Error)[] fixes =
        [
            ("port", 443, "端口格式无效: port"),
            ("password", "test-only", "缺失必填字段或为空: password"),
            ("idle_timeout", "30", "字段 'idle_timeout'"),
            ("idle_session_check_interval", "30", "字段 'idle_session_check_interval'"),
            ("min_idle_session", 0, "字段 'min_idle_session'"),
            ("client_metadata", "", "字段 'client-metadata'"),
            ("client-fingerprint", "none", "字段 'client-fingerprint'")
        ];
        foreach (var fix in fixes)
        {
            var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("anytls", fields)))!;

            Assert.That(result.Message,
                Does.StartWith("AnyTLS 节点 'test-node' 解析失败 -> ").And.Contain(fix.Error));
            fields[fix.Field] = fix.Value;
        }
        Assert.That(ParseAndEmit(CreateNode("anytls", fields)), Is.InstanceOf<ProxyOutbound>());
    }

    [Test]
    public void EmittingAnyTlsForMultiplePlatformsPreservesExplicitZeroAndEmptyMetadata()
    {
        AnyTlsNode node = ParseAnyTls(CreateNode("anytls", new Hashtable
        {
            ["password"] = " test-only ",
            ["idle_timeout"] = "15",
            ["idle_session_check_interval"] = ".5s",
            ["min_idle_session"] = 0,
            ["client_metadata"] = "",
            ["alpn"] = new[] { "h2" }
        }));
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            var outbound = (AnyTlsOutbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(node, BoxForgeProfile.Default.Resolve(platform).Settings));
            Assert.That(outbound.Password, Is.EqualTo(" test-only "));
            Assert.That(outbound.IdleSessionTimeout, Is.EqualTo("15s"));
            Assert.That(outbound.IdleSessionCheckInterval, Is.EqualTo(".5s"));
            Assert.That(outbound.MinIdleSession, Is.Zero);
            Assert.That(outbound.ClientMetadata, Is.Empty);
            Assert.That(outbound.Tls!.Alpn, Is.EqualTo(new[] { "h2" }));
            Assert.That(SerializeOutbound(outbound), Does.Contain("\"client_metadata\": \"\""));
            outbound.Tls.Alpn!.Clear();
        }
        Assert.That(node.Tls.ApplicationProtocols, Is.EqualTo(new[] { "h2" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TrojanIrDistinguishesProtocolRequiredTlsFromExplicitTls(bool explicitTls)
    {
        var fields = new Hashtable { ["password"] = " test-only " };
        if (explicitTls) fields["tls"] = true;
        TrojanNode node = ParseTrojan(CreateNode("trojan", fields));
        TrojanOutbound outbound = SingboxNodeEmitter.Emit(node);

        Assert.Multiple(() =>
        {
            Assert.That(node.TlsEnabled.Value, Is.EqualTo(explicitTls ? true : (bool?)null));
            Assert.That(node.TlsEnabled.IsSpecified, Is.EqualTo(explicitTls));
            Assert.That(outbound.Tls!.Enabled, Is.True);
            Assert.That(outbound.Password, Is.EqualTo(" test-only "));
        });
    }

    [TestCase(false)]
    [TestCase(null)]
    public void TrojanStillRejectsExplicitDisabledOrNullTls(bool? value)
    {
        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("trojan", new Hashtable
        {
            ["password"] = "test-only",
            ["tls"] = value
        })))!;

        Assert.That(result.Message, Is.EqualTo(
            "Trojan 节点 'test-node' 解析失败 -> 字段 'tls' 为 false 与此协议要求的 TLS 连接冲突"));
    }

    [Test]
    public void TrojanEmitterRejectsMissingTlsAndContradictoryActivation()
    {
        TrojanNode node = ParseTrojan(CreateNode("trojan", new Hashtable { ["password"] = "test-only" }));
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(node with { Tls = null! }));
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(node with
            {
                TlsEnabled = node.TlsEnabled with { Value = false }
            }));
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(node with
            {
                TlsEnabled = node.TlsEnabled with { IsSpecified = true, Value = null }
            }));
        });
    }

    [TestCase("vless", false)]
    [TestCase("trojan", false)]
    [TestCase("vless", true)]
    [TestCase("trojan", true)]
    public void TlsPreservesAliasesAndNestedRealityValues(string protocol, bool aliases)
    {
        string nameField = aliases ? "servername" : "sni";
        string fingerprintField = aliases ? "client_fingerprint" : "client-fingerprint";
        string realityField = aliases ? "reality_opts" : "reality-opts";
        string keyField = aliases ? "public_key" : "public-key";
        string shortIdField = aliases ? "short_id" : "short-id";
        TlsSettings tls = ParseTls(protocol, new Hashtable
        {
            [nameField] = " tls.example.com ",
            [fingerprintField] = "chrome",
            [realityField] = new Hashtable { [keyField] = RealityPublicKey, [shortIdField] = " Aa00 " }
        });
        OutboundTls emitted = SingboxNodeEmitter.EmitTls(tls)!;
        Assert.Multiple(() =>
        {
            Assert.That(emitted.ServerName, Is.EqualTo("tls.example.com"));
            Assert.That(emitted.Utls!.Fingerprint, Is.EqualTo("chrome"));
            Assert.That(emitted.Reality!.PublicKey, Is.EqualTo(RealityPublicKey));
            Assert.That(emitted.Reality.ShortId, Is.EqualTo("Aa00"));
        });
    }

    [TestCase("vless", "omitted")]
    [TestCase("trojan", "omitted")]
    [TestCase("vless", "null")]
    [TestCase("trojan", "null")]
    [TestCase("vless", "empty")]
    [TestCase("trojan", "empty")]
    public void TlsFallsBackToServerForMissingOrEmptyNames(string protocol, string input)
    {
        var fields = new Hashtable();
        if (input != "omitted") fields["servername"] = input == "null" ? null : " ";
        TlsSettings tls = ParseTls(protocol, fields);
        Assert.That(tls.ServerName, Is.EqualTo("node.example.com"));
        Assert.That(SingboxNodeEmitter.EmitTls(tls)!.ServerName, Is.EqualTo("node.example.com"));
    }

    [TestCase("vless", "omitted", null)]
    [TestCase("trojan", "omitted", null)]
    [TestCase("vless", "null", null)]
    [TestCase("trojan", "null", null)]
    [TestCase("vless", "false", false)]
    [TestCase("trojan", "false", false)]
    [TestCase("vless", "true", true)]
    [TestCase("trojan", "true", true)]
    public void TlsPreservesCertificateValidationSetting(string protocol, string input, bool? expected)
    {
        var fields = new Hashtable();
        if (input != "omitted") fields["skip-cert-verify"] = expected;
        TlsSettings tls = ParseTls(protocol, fields);
        Assert.That(tls.AllowInvalidCertificate, Is.EqualTo(expected));
        Assert.That(SingboxNodeEmitter.EmitTls(tls)!.Insecure, Is.EqualTo(expected));
    }

    [TestCase("vless", false, null)]
    [TestCase("trojan", false, null)]
    [TestCase("vless", true, null)]
    [TestCase("trojan", true, null)]
    [TestCase("vless", true, "")]
    [TestCase("trojan", true, "")]
    [TestCase("vless", true, "none")]
    [TestCase("trojan", true, "none")]
    public void TlsOmitsUtlsForMissingOrNativeFingerprint(string protocol, bool supplied, string? value)
    {
        var fields = new Hashtable();
        if (supplied) fields["client_fingerprint"] = value;
        TlsSettings tls = ParseTls(protocol, fields);
        Assert.That(tls.ClientFingerprint, Is.Null);
        Assert.That(SingboxNodeEmitter.EmitTls(tls)!.Utls, Is.Null);
    }

    [Test]
    public void EmittingTrojanForMultiplePlatformsDoesNotMutateIr()
    {
        TrojanNode node = ParseTrojan(CreateNode("trojan", new Hashtable
        {
            ["password"] = "test-only",
            ["alpn"] = new[] { "h2", "http/1.1", "h2" }
        }));
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            var outbound = (TrojanOutbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(node, BoxForgeProfile.Default.Resolve(platform).Settings));
            Assert.That(outbound.Tls!.Alpn, Is.EqualTo(new[] { "h2", "http/1.1", "h2" }));
            outbound.Tls.Alpn!.Clear();
        }
        Assert.That(node.Tls.ApplicationProtocols, Is.EqualTo(new[] { "h2", "http/1.1", "h2" }));
    }

    [TestCase("omitted", null)]
    [TestCase("null", null)]
    [TestCase("false", false)]
    [TestCase("true", true)]
    public void VlessEnablesTlsOnlyWhenRequested(string input, bool? expected)
    {
        var fields = new Hashtable { ["uuid"] = "test-only" };
        if (input != "omitted") fields["tls"] = expected;
        VlessNode node = ParseVless(CreateNode("vless", fields));

        Assert.Multiple(() =>
        {
            Assert.That(node.TlsEnabled, Is.EqualTo(expected));
            Assert.That(node.Tls is not null, Is.EqualTo(expected == true));
        });
        node.Validate();
    }

    [TestCase(null, null, "Xudp")]
    [TestCase("packet-encoding", null, "Xudp")]
    [TestCase("packet_encoding", "packet", "PacketAddress")]
    [TestCase("packet-encoding", "PACKET", "Xudp")]
    public void VlessPreservesEffectiveDatagramEncoding(
        string? field, string? value, string expected)
    {
        var fields = new Hashtable { ["uuid"] = "test-only" };
        if (field is not null) fields[field] = value;
        VlessNode node = ParseVless(CreateNode("vless", fields));

        Assert.Multiple(() =>
        {
            Assert.That(node.DatagramEncoding.ToString(), Is.EqualTo(expected));
            Assert.That(node.Flow, Is.EqualTo(VlessFlow.None));
        });
    }

    [Test]
    public void VlessIrRejectsTlsContradictionsBeforeEmission()
    {
        VlessNode node = ParseVless(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "test-only",
            ["tls"] = true
        }));
        VlessNode missingTls = node with { Tls = null };
        VlessNode disabledTls = node with { TlsEnabled = false };
        VlessNode invalidReality = node with
        {
            Tls = node.Tls! with
            {
                Reality = new RealitySettings(
                    RealityPublicKey,
                    "00")
            }
        };

        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(missingTls));
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(disabledTls));
            Assert.Throws<InvalidOperationException>(() => SingboxNodeEmitter.Emit(invalidReality));
        });
    }

    [Test]
    public void EmittingVlessForMultiplePlatformsDoesNotMutateIr()
    {
        VlessNode node = ParseVless(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "test-only",
            ["tls"] = true,
            ["skip-cert-verify"] = false,
            ["alpn"] = new[] { "h2", "http/1.1", "h2" }
        }));
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            var outbound = (VlessOutbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(
                node, BoxForgeProfile.Default.Resolve(platform).Settings));
            Assert.That(outbound.Tls!.Insecure, Is.False);
            Assert.That(outbound.Tls.Alpn, Is.EqualTo(new[] { "h2", "http/1.1", "h2" }));
            outbound.Tls.Alpn!.Clear();
        }
        Assert.That(node.Tls!.ApplicationProtocols, Is.EqualTo(new[] { "h2", "http/1.1", "h2" }));
    }

    [TestCase("trojan", "port", "443")]
    [TestCase("anytls", "min-idle-session", "1")]
    [TestCase("ss", "udp-over-tcp-version", "1")]
    [TestCase("hysteria2", "ports", "443")]
    [TestCase("hysteria2", "obfs-min-packet-size", "512")]
    [TestCase("hysteria2", "obfs-max-packet-size", "1200")]
    public void IntegerFieldsUseInvariantSigns(string protocol, string field, string number)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.PositiveSign = "^";
        CultureInfo.CurrentCulture = culture;
        try
        {
            var fields = new Hashtable { ["password"] = "test-only" };
            if (protocol == "ss")
            {
                fields["cipher"] = "aes-128-gcm";
                fields["udp-over-tcp"] = true;
            }
            if (field.StartsWith("obfs-", StringComparison.Ordinal))
            {
                fields["obfs"] = "gecko";
                fields["obfs-password"] = "test-only";
            }

            fields[field] = "+" + number;
            Assert.That(ParseAndEmit(CreateNode(protocol, fields)), Is.InstanceOf<ProxyOutbound>());
            fields[field] = "^" + number;
            Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode(protocol, fields)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase("idle-session-timeout", "30", "30s")]
    [TestCase("idle_session_timeout", "45s", "45s")]
    [TestCase("idle-timeout", "1500ms", "1500ms")]
    [TestCase("idle_timeout", "1m30s", "1m30s")]
    public void AnyTlsMapsTimeoutToOfficialField(
        string inputKey,
        string inputValue,
        string expected)
    {
        AnyTlsOutbound outbound = Convert<AnyTlsOutbound>(CreateNode("anytls", new Hashtable
        {
            ["password"] = "secret",
            [inputKey] = inputValue
        }));

        string json = SerializeOutbound(outbound);

        Assert.Multiple(() =>
        {
            Assert.That(outbound.IdleSessionTimeout, Is.EqualTo(expected));
            Assert.That(json, Does.Contain($"\"idle_session_timeout\": \"{expected}\""));
            Assert.That(json, Does.Not.Contain("\"idle_timeout\""));
        });
    }

    [TestCase("packet-encoding", "packetaddr", "packetaddr")]
    [TestCase("packet_encoding", "XUDP", "xudp")]
    [TestCase("packet-encoding", "", "xudp")]
    [TestCase("packet-encoding", "packet", "packetaddr")]
    [TestCase("packet-encoding", "PACKETADDR", "xudp")]
    [TestCase("packet-encoding", " packetaddr ", "xudp")]
    [TestCase("packet-encoding", "unknown", "xudp")]
    [TestCase("packet-encoding", "packet_addr", "xudp")]
    [TestCase("packet-encoding", "none", "xudp")]
    public void VlessMapsPacketEncodingFromSource(
        string inputKey,
        string inputValue,
        string expected)
    {
        VlessOutbound outbound = Convert<VlessOutbound>(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            [inputKey] = inputValue
        }));

        string json = SerializeOutbound(outbound);
        Assert.Multiple(() =>
        {
            Assert.That(outbound.PacketEncoding, Is.EqualTo(expected));
            Assert.That(json, Does.Contain($"\"packet_encoding\": \"{expected}\""));
        });
    }

    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("short-ignored", null)]
    [TestCase("xtls-rprx-visio", null)]
    [TestCase("none", null)]
    [TestCase("invalid", null)]
    [TestCase("xtls-rprx-vision", "xtls-rprx-vision")]
    [TestCase("xtls-rprx-vision-udp443", "xtls-rprx-vision")]
    [TestCase("xtls-rprx-vision任意后缀", "xtls-rprx-vision")]
    [TestCase("xtls-rprx-vision-foo", "xtls-rprx-vision")]
    public void VlessMapsEffectiveSourceFlow(string? flow, string? expected)
    {
        VlessOutbound outbound = Convert<VlessOutbound>(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["flow"] = flow
        }));
        Assert.That(outbound.Flow, Is.EqualTo(expected));
    }

    [TestCase("unsupported-flow")]
    [TestCase("XTLS-RPRX-VISION")]
    [TestCase("不支持的流控制协议")]
    public void VlessRejectsUnsupportedSourceFlow(string flow)
    {
        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["flow"] = flow
        })))!;

        Assert.That(result.Message, Does.Contain("flow"));
    }

    [TestCase("ss")]
    [TestCase("trojan")]
    [TestCase("hysteria2")]
    [TestCase("anytls")]
    public void PasswordPreservesWhitespaceThroughConversionAndSerialization(string protocol)
    {
        foreach (string password in new[] { " test-only ", "  " })
        {
            var extra = new Hashtable { ["password"] = password };
            if (protocol == "ss")
                extra["cipher"] = "aes-128-gcm";
            ProxyOutbound outbound = Convert<ProxyOutbound>(CreateNode(protocol, extra));
            using var json = System.Text.Json.JsonDocument.Parse(SerializeOutbound(outbound));
            Assert.That(json.RootElement.GetProperty("outbounds")[0].GetProperty("password").GetString(),
                Is.EqualTo(password), protocol);
        }
    }

    [Test]
    public void VlessKeepsXudpDefaultWhenSourceOmitsPacketEncoding()
    {
        VlessOutbound outbound = Convert<VlessOutbound>(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001"
        }));

        Assert.That(outbound.PacketEncoding, Is.EqualTo("xudp"));
    }

    [TestCase(null, "00", "Reality 缺失必填字段或为空: public-key")]
    [TestCase("not-a-key", "00", "Reality public-key 必须是 32 字节的 Base64URL 公钥")]
    [TestCase(RealityPublicKey, null, "Reality 缺失必填字段: short-id")]
    [TestCase(RealityPublicKey, "abc", "Reality short-id 必须是 0 到 8 字节的偶数位十六进制字符串")]
    [TestCase(RealityPublicKey, "001122334455667788", "Reality short-id 必须是 0 到 8 字节的偶数位十六进制字符串")]
    public void RealityRejectsInvalidRequiredFields(
        string? publicKey,
        string? shortId,
        string expectedError)
    {
        var reality = new Hashtable();
        if (publicKey != null)
        {
            reality["public-key"] = publicKey;
        }
        if (shortId != null)
        {
            reality["short-id"] = shortId;
        }

        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(
            CreateNode("vless", new Hashtable
            {
                ["uuid"] = "00000000-0000-4000-8000-000000000001",
                ["tls"] = true,
                ["client-fingerprint"] = "chrome",
                ["reality-opts"] = reality
            })))!;

        Assert.That(result.Message, Does.Contain(expectedError));
    }

    [TestCase("")]
    [TestCase("00")]
    [TestCase("0011223344556677")]
    public void RealityAcceptsValidShortIds(string shortId)
    {
        VlessOutbound outbound = Convert<VlessOutbound>(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["tls"] = true,
            ["client-fingerprint"] = "chrome",
            ["reality-opts"] = new Hashtable
            {
                ["public-key"] = RealityPublicKey,
                ["short-id"] = shortId
            }
        }));

        Assert.That(outbound.Tls?.Reality?.ShortId, Is.EqualTo(shortId));
    }

    [TestCase("chrome")]
    [TestCase("firefox")]
    [TestCase("safari")]
    [TestCase("ios")]
    [TestCase("android")]
    [TestCase("edge")]
    [TestCase("360")]
    [TestCase("qq")]
    [TestCase("randomized")]
    public void TlsPreservesSupportedFingerprintNames(string fingerprint)
    {
        TrojanOutbound outbound = Convert<TrojanOutbound>(CreateNode("trojan", new Hashtable
        {
            ["password"] = "test-only",
            ["client-fingerprint"] = fingerprint
        }));
        Assert.That(outbound.Tls!.Utls!.Fingerprint, Is.EqualTo(fingerprint));
        Assert.That(outbound.Tls.Utls.Enabled, Is.True);
    }

    [TestCase("client-fingerprint", "none")]
    [TestCase("client_fingerprint", "none")]
    [TestCase("client-fingerprint", "")]
    public void NativeTlsFingerprintDoesNotGenerateUtls(string field, string fingerprint)
    {
        TrojanOutbound outbound = Convert<TrojanOutbound>(CreateNode("trojan", new Hashtable
        {
            ["password"] = "test-only",
            [field] = fingerprint
        }));
        Assert.That(outbound.Tls!.Utls, Is.Null);
        Assert.That(SerializeOutbound(outbound), Does.Not.Contain("\"utls\""));
    }

    [TestCase("chrome120")]
    [TestCase("firefox120")]
    [TestCase("safari16")]
    [TestCase("chrome_psk")]
    [TestCase("chrome_psk_shuffle")]
    [TestCase("chrome_padding_psk_shuffle")]
    [TestCase("chrome_pq")]
    [TestCase("chrome_pq_psk")]
    [TestCase("random")]
    [TestCase("unknown")]
    [TestCase("CHROME")]
    public void TlsRejectsFingerprintsWithoutAnEquivalentTargetProfile(string fingerprint)
    {
        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("trojan", new Hashtable
        {
            ["password"] = "test-only",
            ["client-fingerprint"] = fingerprint
        })))!;

        Assert.That(result.Message, Does.Contain("client-fingerprint"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("none")]
    public void RealityRequiresAnExplicitEffectiveUtlsFingerprint(string? fingerprint)
    {
        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["tls"] = true,
            ["client-fingerprint"] = fingerprint,
            ["reality-opts"] = new Hashtable { ["public-key"] = RealityPublicKey, ["short-id"] = "00" }
        })))!;

        Assert.That(result.Message, Does.Contain("client-fingerprint"));
    }

    [TestCase(null)]
    [TestCase(false)]
    public void VlessRealityDoesNotImplicitlyEnableTls(bool? tls)
    {
        var fields = new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["client-fingerprint"] = "chrome",
            ["reality-opts"] = new Hashtable { ["public-key"] = RealityPublicKey, ["short-id"] = "00" }
        };
        if (tls.HasValue) fields["tls"] = tls.Value;
        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!;

        Assert.That(result.Message, Does.Contain("显式启用 tls"));
    }

    [TestCase("invalid")]
    [TestCase("0")]
    [TestCase("0s")]
    public void AnyTlsRejectsInvalidTimeout(string timeout)
    {
        var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(
            CreateNode("anytls", new Hashtable
            {
                ["password"] = "secret",
                ["idle-session-timeout"] = timeout
            })))!;

        Assert.That(
            result.Message,
            Does.Contain("AnyTLS").And.Contain("idle-session-timeout"));
    }

    [TestCase("vless")]
    [TestCase("trojan")]
    public void NativeTcpAllowsMissingEmptyAndNormalizedNetwork(string protocol)
    {
        foreach (string? network in new string?[] { null, "", " ", "tcp", " TCP " })
        {
            var fields = new Hashtable
            {
                [protocol == "vless" ? "uuid" : "password"] = protocol == "vless"
                    ? "00000000-0000-4000-8000-000000000001" : "test-only",
                ["tls"] = true
            };
            if (network is not null) fields["network"] = network;
            ProxyOutbound outbound = Convert<ProxyOutbound>(CreateNode(protocol, fields));
            Assert.That(SerializeOutbound(outbound), Does.Not.Contain("\"transport\""));
        }
    }

    [TestCase("vless")]
    [TestCase("trojan")]
    [TestCase("anytls")]
    [TestCase("hysteria2")]
    [TestCase("tuic")]
    public void CertificateFingerprintConvertsDigestBytesAndPreservesTlsSettings(string protocol)
    {
        const string hex = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";
        const string expected = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
        var fields = new Hashtable
        {
            [protocol == "vless" ? "uuid" : "password"] = protocol == "vless"
                ? "00000000-0000-4000-8000-000000000001" : "test-only",
            ["tls"] = true
        };
        if (protocol == "tuic") fields["uuid"] = "00000000-0000-4000-8000-000000000001";
        Assert.That(SerializeOutbound(Convert<ProxyOutbound>(CreateNode(protocol, fields))),
            Does.Not.Contain("certificate_sha256"));
        foreach (string value in new[] { hex, hex.ToUpperInvariant(), " \t" + string.Join(":", Enumerable.Range(0, 32).Select(i => hex.Substring(i * 2, 2))) + "\r\n" })
        foreach (bool? insecure in new bool?[] { null, false, true })
        {
            fields["fingerprint"] = value;
            if (insecure.HasValue) fields["skip-cert-verify"] = insecure.Value;
            else fields.Remove("skip-cert-verify");
            ProxyNode source = ProxyNodeParser.Parse(CreateNode(protocol, fields));
            foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
            {
                ProxyOutbound outbound = SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(
                    source, BoxForgeProfile.Default.Resolve(platform).Settings));
                using var json = System.Text.Json.JsonDocument.Parse(SerializeOutbound(outbound));
                var hashes = json.RootElement.GetProperty("outbounds")[0].GetProperty("tls").GetProperty("certificate_sha256");
                Assert.That(hashes.GetArrayLength(), Is.EqualTo(1));
                Assert.That(hashes[0].GetString(), Is.EqualTo(expected));
                Assert.That(GetTls(outbound)!.Insecure, Is.EqualTo(insecure));
                Assert.That(GetTls(outbound)!.Utls, Is.Null);
            }
        }
        foreach (object? malformed in new object?[] { null, "", "chrome", new string('a', 63), new string('a', 65), new string('g', 64), hex[..32] + " " + hex[32..], 42, new[] { hex }, new Hashtable() })
        {
            fields["fingerprint"] = malformed;
            var error = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode(protocol, fields)))!;
            Assert.That(error.Diagnostics.Single().Path, Is.EqualTo("source.fingerprint"));
        }
    }

    [Test]
    public void CertificateFingerprintRejectsDisabledTlsRealityAndTrustCertificate()
    {
        var fields = new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["fingerprint"] = new string('a', 64)
        };
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!.Message,
            Does.Contain("需要启用 TLS"));
        fields["tls"] = true;
        fields["reality-opts"] = new Hashtable { ["public-key"] = RealityPublicKey, ["short-id"] = "00" };
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!.Message,
            Does.Contain("Reality 不支持"));
        fields.Remove("reality-opts");
        using var key = System.Security.Cryptography.ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=node.example.com", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        fields["certificate"] = certificate.ExportCertificatePem();
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!.Message,
            Does.Contain("不能与 certificate 同时使用"));
    }

    [TestCase("vless")]
    [TestCase("trojan")]
    [TestCase("anytls")]
    [TestCase("hysteria2")]
    [TestCase("tuic")]
    public void SharedTlsCertificatePreservesPemAndRejectsMalformedInput(string protocol)
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=node.example.com", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string pem = certificate.ExportCertificatePem();
        var fields = new Hashtable
        {
            [protocol == "vless" ? "uuid" : "password"] = protocol == "vless"
                ? "00000000-0000-4000-8000-000000000001" : "test-only",
            ["tls"] = true
        };
        if (protocol == "tuic") fields["uuid"] = "00000000-0000-4000-8000-000000000001";
        Assert.That(SerializeOutbound(Convert<ProxyOutbound>(CreateNode(protocol, fields))),
            Does.Not.Contain("\"certificate\""));
        foreach (object value in new object[] { pem, pem.Split('\n'), new[] { pem, pem } })
        {
            fields["certificate"] = value;
            string expected = value is string text ? text : string.Join("\n", (string[])value);
            ProxyNode source = ProxyNodeParser.Parse(CreateNode(protocol, fields));
            foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
            {
                ProxyOutbound outbound = SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(
                    source, BoxForgeProfile.Default.Resolve(platform).Settings));
                using var json = System.Text.Json.JsonDocument.Parse(SerializeOutbound(outbound));
                Assert.That(json.RootElement.GetProperty("outbounds")[0].GetProperty("tls").GetProperty("certificate").GetString(), Is.EqualTo(expected));
                Assert.That(GetTls(outbound)!.Insecure, Is.Null);
            }
        }
        foreach (object? malformed in new object?[]
        {
            null, "", " ", "/tmp/ca.pem", "-----BEGIN CERTIFICATE-----\ninvalid\n-----END CERTIFICATE-----",
            " " + pem, pem + " " + pem,
            pem + "\n-----BEGIN PRIVATE KEY-----\nAQID\n-----END PRIVATE KEY-----",
            new[] { "-----BEGIN RSA PRIVATE KEY-----", "AQID", "-----END RSA PRIVATE KEY-----", pem },
            pem + "\n-----BEGIN CERTIFICATE-----\ninvalid\n-----END CERTIFICATE-----",
            42, Array.Empty<string>(), new object[] { pem, 42 }, new Hashtable()
        })
        {
            fields["certificate"] = malformed;
            var error = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode(protocol, fields)))!;
            Assert.That(error.Diagnostics.Single().Path, Is.EqualTo("source.certificate"));
            Assert.That(error.Message, Does.Not.Contain(pem));
        }
    }

    [Test]
    public void ServerCertificateRequiresTlsAndRejectsRealityAndClientKey()
    {
        var fields = new Hashtable { ["uuid"] = "00000000-0000-4000-8000-000000000001", ["certificate"] = "unused" };
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!.Message,
            Does.Contain("需要启用 TLS"));
        fields["tls"] = true;
        fields["reality-opts"] = new Hashtable { ["public-key"] = RealityPublicKey, ["short-id"] = "00" };
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!.Message,
            Does.Contain("Reality 不使用"));
        fields.Remove("certificate");
        fields.Remove("reality-opts");
        fields["private-key"] = "test-only-secret";
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("vless", fields)))!.Message,
            Does.Contain("private-key").And.Not.Contain("test-only-secret"));
    }

    [TestCase("vless")]
    [TestCase("trojan")]
    [TestCase("anytls")]
    [TestCase("hysteria2")]
    public void SharedTlsAlpnPreservesOrderDuplicatesAndAbsence(string protocol)
    {
        var fields = new Hashtable
        {
            [protocol == "vless" ? "uuid" : "password"] = protocol == "vless"
                ? "00000000-0000-4000-8000-000000000001" : "test-only",
            ["tls"] = true
        };
        ProxyOutbound absent = Convert<ProxyOutbound>(CreateNode(protocol, fields));
        fields["alpn"] = new[] { "h2", "http/1.1", "h2" };
        ProxyOutbound present = Convert<ProxyOutbound>(CreateNode(protocol, fields));
        Assert.That(GetTls(absent)!.Alpn, Is.Null);
        Assert.That(GetTls(present)!.Alpn, Is.EqualTo(new[] { "h2", "http/1.1", "h2" }));
        fields["alpn"] = Array.Empty<string>();
        ProxyOutbound empty = Convert<ProxyOutbound>(CreateNode(protocol, fields));
        Assert.That(GetTls(empty)!.Alpn, Is.Empty);
        Assert.That(SerializeOutbound(empty), Does.Not.Contain("\"alpn\""));
        foreach (object malformed in new object[] { "h2", new object[] { 1 } })
        {
            fields["alpn"] = malformed;
            var result = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode(protocol, fields)))!;

            Assert.That(result.Message, Does.Contain("alpn"));
        }
    }

    [TestCase("vless")]
    [TestCase("trojan")]
    public void TuningPreservesNativeRealityTlsAndExplicitConnectionSettings(string protocol)
    {
        ProxyNode source = ProxyNodeParser.Parse(CreateNode(protocol, new Hashtable
        {
            [protocol == "vless" ? "uuid" : "password"] = protocol == "vless"
                ? "00000000-0000-4000-8000-000000000001" : "test-only",
            ["tls"] = true,
            ["alpn"] = new[] { "h2" },
            ["client-fingerprint"] = "chrome",
            ["reality-opts"] = new Hashtable { ["public-key"] = RealityPublicKey, ["short-id"] = "00" }
        })) with
        { Connection = new ConnectionSettings("9s", "2m", "15s") };
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            ProxyOutbound tuned = SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(source, BoxForgeProfile.Default.Resolve(platform).Settings));
            OutboundTls tls = GetTls(tuned)!;
            Assert.That(SerializeOutbound(tuned), Is.EqualTo(SerializeOutbound(SingboxNodeEmitter.Emit(source))));
            Assert.That(tls.Alpn, Is.EqualTo(new[] { "h2" }));
            Assert.That(tls.Utls!.Fingerprint, Is.EqualTo("chrome"));
            Assert.That(tls.Reality!.PublicKey, Is.EqualTo(RealityPublicKey));
            Assert.That(tuned.ConnectTimeout, Is.EqualTo("9s"));
            Assert.That(tuned.TcpKeepAlive, Is.EqualTo("2m"));
            Assert.That(tuned.TcpKeepAliveInterval, Is.EqualTo("15s"));
        }
    }

    [Test]
    public void TuicDefaultsAndOptionsPreserveV5AuthenticationAndQuicTls()
    {
        const string uuid = "00000000-0000-4000-8000-000000000001";
        var fields = new Hashtable { ["uuid"] = uuid, ["password"] = "  secret  " };
        var source = (TuicNode)ProxyNodeParser.Parse(CreateNode("tuic", fields));
        foreach (TargetPlatform platform in Enum.GetValues<TargetPlatform>())
        {
            var outbound = (TuicOutbound)SingboxNodeEmitter.Emit(OutboundTuningPolicy.Apply(
                source, BoxForgeProfile.Default.Resolve(platform).Settings));
            Assert.Multiple(() =>
            {
                Assert.That(outbound.Uuid, Is.EqualTo(uuid));
                Assert.That(outbound.Password, Is.EqualTo("  secret  "));
                Assert.That(outbound.ServerPort, Is.EqualTo(443));
                Assert.That(outbound.KeepAlivePeriod, Is.EqualTo("10000ms"));
                Assert.That(outbound.Tls.Enabled, Is.True);
                Assert.That(outbound.Tls.Alpn, Is.EqualTo(new[] { "h3" }));
                Assert.That(outbound.Tls.Utls, Is.Null);
                Assert.That(outbound.Tls.Insecure, Is.Null);
                Assert.That(outbound.ZeroRttHandshake, Is.Null);
                Assert.That(outbound.UdpRelayMode, Is.Null);
            });
            using var json = System.Text.Json.JsonDocument.Parse(SerializeOutbound(outbound));
            Assert.That(json.RootElement.GetProperty("outbounds")[0].GetProperty("type").GetString(), Is.EqualTo("tuic"));
        }
        fields["password"] = "";
        Assert.That(Convert<TuicOutbound>(CreateNode("tuic", fields)).Password, Is.Empty);
        fields.Remove("password");
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("tuic", fields)))!.Message,
            Does.Contain("password"));
        fields["password"] = "  secret  ";
        fields["congestion-controller"] = "bbr";
        fields["udp-relay-mode"] = "quic";
        fields["reduce-rtt"] = true;
        fields["heartbeat-interval"] = 2500;
        fields["ip"] = "192.0.2.10";
        fields["alpn"] = new[] { "custom", "h3", "custom" };
        fields["disable-sni"] = true;
        fields["skip-cert-verify"] = false;
        var configured = Convert<TuicOutbound>(CreateNode("tuic", fields));
        Assert.Multiple(() =>
        {
            Assert.That(configured.Server, Is.EqualTo("192.0.2.10"));
            Assert.That(configured.Tls.ServerName, Is.EqualTo("node.example.com"));
            Assert.That(configured.Tls.DisableSni, Is.True);
            Assert.That(configured.Tls.Insecure, Is.True);
            Assert.That(configured.Tls.Alpn, Is.EqualTo(new[] { "custom", "h3", "custom" }));
            Assert.That(configured.KeepAlivePeriod, Is.EqualTo("2500ms"));
            Assert.That(configured.CongestionControl, Is.EqualTo("bbr"));
            Assert.That(configured.UdpRelayMode, Is.EqualTo("quic"));
            Assert.That(configured.ZeroRttHandshake, Is.True);
        });
        foreach (int heartbeat in new[] { 0, -1 })
        {
            fields["heartbeat-interval"] = heartbeat;
            Assert.That(Convert<TuicOutbound>(CreateNode("tuic", fields)).KeepAlivePeriod, Is.EqualTo("10000ms"));
        }
        fields.Remove("udp-relay-mode");
        fields["udp-over-stream"] = true;
        fields["udp-over-stream-version"] = 2;
        Assert.That(Convert<TuicOutbound>(CreateNode("tuic", fields)).UdpOverStream, Is.True);
    }

    [TestCase("uuid", null)]
    [TestCase("uuid", "invalid")]
    [TestCase("password", null)]
    [TestCase("port", 0)]
    [TestCase("tls", false)]
    [TestCase("tls", null)]
    [TestCase("heartbeat-interval", "10s")]
    [TestCase("heartbeat-interval", "2147483648")]
    [TestCase("disable-sni", "invalid")]
    [TestCase("reduce-rtt", "invalid")]
    [TestCase("ip", "not-an-ip")]
    [TestCase("ip", " ")]
    [TestCase("ip", "::1")]
    [TestCase("congestion-controller", "bbr_meta_v2")]
    [TestCase("udp-relay-mode", "invalid")]
    [TestCase("token", "test-secret-token")]
    [TestCase("max-open-streams", 20)]
    [TestCase("max-udp-relay-packet-size", 1500)]
    [TestCase("recv-window", 1000)]
    [TestCase("fast-open", true)]
    [TestCase("client-fingerprint", "chrome")]
    [TestCase("udp-over-stream-version", 3)]
    public void TuicRejectsInvalidOrUnmappedFieldsWithoutLeakingCredentials(string field, object? value)
    {
        var fields = new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["password"] = "test-secret-password",
            [field] = value
        };
        var error = Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("tuic", fields)))!;
        Assert.That(error.Diagnostics.Single().Path, Is.EqualTo("source." + field));
        Assert.That(error.Message, Does.Not.Contain("test-secret-password").And.Not.Contain("test-secret-token"));
    }

    [Test]
    public void TuicRejectsEmptyAlpnAndLegacyUdpOverStream()
    {
        var fields = new Hashtable
        {
            ["uuid"] = "00000000-0000-4000-8000-000000000001",
            ["password"] = "test-only",
            ["alpn"] = Array.Empty<string>()
        };
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("tuic", fields)))!.Message,
            Does.Contain("ALPN"));
        fields.Remove("alpn");
        fields["udp-over-stream"] = true;
        foreach (int? version in new int?[] { null, 0, 1 })
        {
            if (version.HasValue) fields["udp-over-stream-version"] = version.Value;
            else fields.Remove("udp-over-stream-version");
            Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("tuic", fields)))!.Message,
                Does.Contain("版本 2"));
        }
        fields["udp-over-stream-version"] = 2;
        fields["udp-relay-mode"] = "native";
        Assert.That(Assert.Throws<NodeParseException>(() => ParseAndEmit(CreateNode("tuic", fields)))!.Message,
            Does.Contain("不能与 udp-over-stream 同时指定"));
    }

    private static ShadowsocksNode ParseShadowsocks(ClashProxyNode source) =>
        (ShadowsocksNode)ProxyNodeParser.Parse(source);

    private static Hysteria2Node ParseHysteria2(ClashProxyNode source) =>
        (Hysteria2Node)ProxyNodeParser.Parse(source);

    private static AnyTlsNode ParseAnyTls(ClashProxyNode source) =>
        (AnyTlsNode)ProxyNodeParser.Parse(source);

    private static VlessNode ParseVless(ClashProxyNode source) =>
        (VlessNode)ProxyNodeParser.Parse(source);

    private static TrojanNode ParseTrojan(ClashProxyNode source) =>
        (TrojanNode)ProxyNodeParser.Parse(source);

    private static TlsSettings ParseTls(string protocol, Hashtable extra)
    {
        var fields = new Hashtable(extra)
        {
            [protocol == "vless" ? "uuid" : "password"] = "test-only",
            ["tls"] = true
        };
        ClashProxyNode source = CreateNode(protocol, fields);
        return protocol == "vless" ? ParseVless(source).Tls! : ParseTrojan(source).Tls;
    }

    private static OutboundTls? GetTls(ProxyOutbound outbound) => outbound switch
    {
        VlessOutbound vless => vless.Tls,
        TrojanOutbound trojan => trojan.Tls,
        Hysteria2Outbound hysteria2 => hysteria2.Tls,
        AnyTlsOutbound anyTls => anyTls.Tls,
        TuicOutbound tuic => tuic.Tls,
        _ => throw new AssertionException("Expected a TLS-capable outbound.")
    };

    private static ClashProxyNode CreateNode(string type, Hashtable extra)
    {
        var values = new Hashtable
        {
            ["name"] = "test-node",
            ["type"] = type,
            ["server"] = "node.example.com",
            ["port"] = 443
        };
        foreach (DictionaryEntry entry in extra)
        {
            values[entry.Key] = entry.Value;
        }

        return new ClashProxyNode(values);
    }

    private static TOutbound Convert<TOutbound>(ClashProxyNode node) where TOutbound : ProxyOutbound =>
        (TOutbound)ParseAndEmit(node);

    private static ProxyOutbound ParseAndEmit(ClashProxyNode node) =>
        SingboxNodeEmitter.Emit(ProxyNodeParser.Parse(node));

    private static string SerializeOutbound(Outbound outbound) =>
        new ConfigSerializer().Serialize(new SingboxConfig
        {
            Outbounds = [outbound]
        });
}
