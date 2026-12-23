using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoxForge.App;
using BoxForge.Cli;
using BoxForge.Configuration;
using BoxForge.Models;

namespace BoxForge.Tests;

[TestFixture]
public sealed class GenerateCommandParserTests
{
    [Test]
    public void GenerateCommandUsesDocumentedDefaults()
    {
        GenerateCommandParseResult result = GenerateCommandParser.Parse(
            ["generate"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(
                result.Options!.InputDirectory,
                Is.EqualTo(GenerateCommandOptions.DefaultInputDirectory));
            Assert.That(
                result.Options.OutputDirectory,
                Is.EqualTo(GenerateCommandOptions.DefaultOutputDirectory));
            Assert.That(
                result.Options.Platforms,
                Is.EqualTo(new[]
                {
                    TargetPlatform.Android,
                    TargetPlatform.Linux,
                    TargetPlatform.Windows
                }));
        });
    }

    [Test]
    public void OptionsSupportInlineValuesAndCaseInsensitivePlatform()
    {
        GenerateCommandParseResult result = GenerateCommandParser.Parse(
        [
            "GENERATE",
            "--core=/opt/sing-box",
            "--input-dir=inputs",
            "--output-dir=outputs",
            "--platform=linux"
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Options!.CorePath, Is.EqualTo("/opt/sing-box"));
            Assert.That(result.Options.InputDirectory, Is.EqualTo("inputs"));
            Assert.That(result.Options.OutputDirectory, Is.EqualTo("outputs"));
            Assert.That(
                result.Options.Platforms,
                Is.EqualTo(new[] { TargetPlatform.Linux }));
        });
    }

    [TestCaseSource(nameof(InvalidCommands))]
    public void InvalidArgumentsReturnActionableError(
        string[] arguments,
        string expectedError)
    {
        GenerateCommandParseResult result = GenerateCommandParser.Parse(arguments);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Options, Is.Null);
            Assert.That(result.Error, Is.EqualTo(expectedError));
        });
    }

    [TestCase("0")]
    [TestCase("1")]
    [TestCase("2")]
    [TestCase("Windows,Android")]
    [TestCase("Windows,Windows")]
    [TestCase("+1")]
    public void PlatformAcceptsNamesOnly(string value)
    {
        GenerateCommandParseResult result = GenerateCommandParser.Parse(
            ["generate", "--platform", value]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error, Is.EqualTo($"不支持的平台: {value}"));
        });
    }

    [Test]
    public void PlatformNameKeepsSurroundingWhitespaceTolerance()
    {
        GenerateCommandParseResult result = GenerateCommandParser.Parse(
            ["generate", "--platform", " linux "]);
        Assert.That(result.Options!.Platforms, Is.EqualTo(new[] { TargetPlatform.Linux }));
    }

    [TestCase("BOXFORGE_TailscaleEnabled")]
    [TestCase("BOXFORGE_Tailscale__Enabled")]
    [TestCase("BOXFORGE_SingboxApi__Enabled")]
    [TestCase("BOXFORGE_features__api__enabled")]
    [TestCase("BOXFORGE_Profile__typo")]
    [TestCase("BOXFORGE_typo")]
    public async Task InvalidEnvironmentConfigurationReturnsSafeFailure(string key)
    {
        const string invalidValue = "invalid-sensitive-value";
        var result = await RunCliAsync(["generate"], new() { [key] = invalidValue });
        Assert.Multiple(() =>
        {
            Assert.That(result.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(result.Error, Does.Contain("配置值格式无效"));
            Assert.That(result.Error, Does.Contain("BOXFORGE_"));
            Assert.That(result.Error + result.Output, Does.Not.Contain(invalidValue));
            Assert.That(result.Error, Does.Not.Contain("Unhandled exception"));
            Assert.That(result.Error.Trim().Split('\n'), Has.Length.EqualTo(1));
        });
    }

    [Test]
    public async Task ExplicitCoreChecksStdinAndRejectsBeforePublicationWithoutEchoingSecrets()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("POSIX executable fixture");
            return;
        }
        string directory = Directory.CreateTempSubdirectory("boxforge-check-").FullName;
        try
        {
            string input = Directory.CreateDirectory(Path.Combine(directory, "input")).FullName;
            string output = Path.Combine(directory, "output");
            string source = Path.Combine(input, "sample.yaml");
            string core = Path.Combine(directory, "test core");
            await File.WriteAllTextAsync(core, """
                #!/bin/sh
                [ "$*" = "check -c stdin" ] || exit 2
                payload=$(cat)
                echo "$payload" | grep -q 'US01' || { echo secret-marker >&2; exit 3; }
                """);
            File.SetUnixFileMode(core, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            string[] arguments = ["generate", "--input-dir", input, "--output-dir", output, "--core", core, "--platform", "Linux"];
            await File.WriteAllTextAsync(source, ProfileConfigurationTests.Yaml("US01"));
            var first = await RunCliAsync(arguments, []);
            Assert.That(first.ExitCode, Is.Zero, first.Output + first.Error);
            string file = Path.Combine(output, "sample", "Linux", "config.json");
            byte[] previous = await File.ReadAllBytesAsync(file);
            await File.WriteAllTextAsync(source, ProfileConfigurationTests.Yaml("US02"));
            var rejected = await RunCliAsync(arguments, []);
            Assert.That(rejected.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(rejected.Output + rejected.Error, Does.Contain("退出码 3").And.Not.Contain("secret-marker"));
            Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(previous));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task ProfileCommandsGenerateTaiwanAndReportResolvedJsonWithCliPrecedence()
    {
        string directory = Directory.CreateTempSubdirectory("boxforge-cli-profile-").FullName;
        try
        {
            string path = Path.Combine(directory, "profile.json");
            await File.WriteAllTextAsync(path, ProfilePlannerTests.TaiwanProfileJson());
            var environment = new Dictionary<string, string>
            {
                ["BOXFORGE_Profile"] = Path.Combine(directory, "missing.json"),
                ["BOXFORGE_features__api__enabled"] = "true"
            };
            var shown = await RunCliAsync(["profile", "show", "--resolved", "--profile=" + path], environment);
            Assert.That(shown.ExitCode, Is.Zero, shown.Error);
            using var resolved = JsonDocument.Parse(shown.Output);
            Assert.That(resolved.RootElement.GetProperty("route").GetProperty("regions").EnumerateArray().Last().GetProperty("id").GetString(), Is.EqualTo("tw"));
            Assert.That(resolved.RootElement.GetProperty("route").GetProperty("services")[0].GetProperty("default_region").GetString(), Is.EqualTo("tw"));
            Assert.That(resolved.RootElement.GetProperty("route").GetProperty("services").EnumerateArray().Last().GetProperty("id").GetString(), Is.EqualTo("custom"));
            Assert.That(resolved.RootElement.GetProperty("route").GetProperty("rule_sets").EnumerateArray()
                .Single(source => source.GetProperty("tags")[0].GetString() == "ai").GetProperty("url").GetString(),
                Is.EqualTo("https://rules.example.net/ai.srs"));
            Assert.That(resolved.RootElement.GetProperty("features").GetProperty("api").GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(resolved.RootElement.GetProperty("dns").GetProperty("resolvers").GetProperty("domestic_primary").GetProperty("server").GetString(), Is.EqualTo("203.0.113.53"));
            var shownLinux = await RunCliAsync(["profile", "show", "--resolved", "--platform", "Linux", "--profile=" + path], environment);
            Assert.That(shownLinux.ExitCode, Is.Zero, shownLinux.Error);
            using var resolvedLinux = JsonDocument.Parse(shownLinux.Output);
            Assert.Multiple(() =>
            {
                Assert.That(resolvedLinux.RootElement.TryGetProperty("platforms", out _), Is.False);
                Assert.That(resolvedLinux.RootElement.GetProperty("route").GetProperty("tun").GetProperty("multi_queue").GetBoolean(), Is.True);
                Assert.That(resolvedLinux.RootElement.GetProperty("features").GetProperty("api").GetProperty("enabled").GetBoolean(), Is.True);
            });
            string input = Directory.CreateDirectory(Path.Combine(directory, "input")).FullName;
            string output = Path.Combine(directory, "output");
            await File.WriteAllTextAsync(Path.Combine(input, "tw.yaml"), ProfileConfigurationTests.Yaml("TW01", "TW02"));
            string[] arguments = ["generate", "--profile", path, "--input-dir", input, "--output-dir", output];
            var generated = await RunCliAsync(arguments, environment);
            Assert.That(generated.ExitCode, Is.Zero, generated.Output + generated.Error);
            var files = Directory.GetFiles(output, "config.json", SearchOption.AllDirectories);
            Assert.That(files, Has.Length.EqualTo(3));
            var before = files.ToDictionary(file => file, File.ReadAllBytes);
            foreach (string file in files)
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
                Assert.That(document.RootElement.GetProperty("outbounds").EnumerateArray()
                    .Select(outbound => outbound.GetProperty("tag").GetString()), Does.Contain("🇹🇼 TW AUTO"));
                Assert.That(document.RootElement.GetProperty("outbounds").EnumerateArray()
                    .Single(outbound => outbound.GetProperty("tag").GetString() == "AI Taiwan")
                    .GetProperty("default").GetString(), Is.EqualTo("🇹🇼 TW"));
                Assert.That(document.RootElement.GetProperty("route").GetProperty("rules").EnumerateArray()
                    .Any(rule => rule.TryGetProperty("outbound", out var outbound) && outbound.GetString() == "Custom Games"), Is.True);
                var aiSource = document.RootElement.GetProperty("route").GetProperty("rule_set").EnumerateArray()
                    .Single(source => source.GetProperty("tag").ValueKind == JsonValueKind.String && source.GetProperty("tag").GetString() == "ai");
                Assert.That(aiSource.GetProperty("url").GetString(), Is.EqualTo("https://rules.example.net/ai.srs"));
                Assert.That(aiSource.GetProperty("update_interval").GetString(), Is.EqualTo("12h"));
                var bootstrap = document.RootElement.GetProperty("dns").GetProperty("servers").EnumerateArray()
                    .Single(server => server.GetProperty("tag").GetString() == "dns-direct-alidns");
                Assert.That(bootstrap.GetProperty("server").GetString(), Is.EqualTo("203.0.113.53"));
                Assert.That(bootstrap.GetProperty("tls").GetProperty("server_name").GetString(), Is.EqualTo("dns.example.net"));
                Assert.That(document.RootElement.GetProperty("route").GetProperty("rules").EnumerateArray()
                    .Any(rule => rule.TryGetProperty("ip_cidr", out var cidrs) && cidrs[0].GetString() == "203.0.113.53/32"), Is.False,
                    "Resolver overrides must not create client routing exemptions.");
            }
            await File.WriteAllTextAsync(path, """{"unknown":true}""");
            var rejected = await RunCliAsync(arguments, environment);
            Assert.That(rejected.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(rejected.Error, Does.Contain("未知字段"));
            foreach (string file in files) Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(before[file]));
            await File.WriteAllTextAsync(path, """{"dns":{"resolvers":{"domestic_primary":{"server":"dns.example.net","server_name":"dns.example.net"}}}}""");
            rejected = await RunCliAsync(arguments, environment);
            Assert.That(rejected.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(rejected.Error, Does.Contain("resolvers.server"));
            foreach (string file in files) Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(before[file]));
            await File.WriteAllTextAsync(path, """{"route":{"rule_sets":{"append":[{"tags":["missing"],"update_interval":"12h"}]}}}""");
            rejected = await RunCliAsync(arguments, environment);
            Assert.That(rejected.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(rejected.Error, Does.Contain("缺失必填字段"));
            foreach (string file in files) Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(before[file]));
            await File.WriteAllTextAsync(path, """{"route":{"services":{"replace":[{"id":"ai","name":"AI","rule_sets":["ai"],"precedes_domestic_routes":true,"default_region":"missing"}]}}}""");
            rejected = await RunCliAsync(arguments, environment);
            Assert.That(rejected.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(rejected.Error, Does.Contain("default_region"));
            foreach (string file in files) Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(before[file]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task PrefixedEnvironmentStillRejectsParentChildConflicts()
    {
        var result = await RunCliAsync(["profile", "show", "--resolved"], new()
        {
            ["BOXFORGE_features"] = "{}",
            ["BOXFORGE_features__api__enabled"] = "true"
        });
        Assert.Multiple(() =>
        {
            Assert.That(result.ExitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(result.Error, Does.Contain("不能同时设置对象与其子字段"));
        });
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task ProfileIgnoresHostConfiguration(bool conflictingParent, bool prefixedOverride)
    {
        string directory = Directory.CreateTempSubdirectory("boxforge-host-settings-").FullName;
        try
        {
            var settings = new Dictionary<string, object>
            {
                ["Profile"] = new { child = "missing.json" },
                ["TailscaleEnabled"] = "invalid",
                ["dns"] = new { timeout = "invalid" },
                ["features"] = conflictingParent ? """{"api":{"enabled":true}}""" : new { api = new { enabled = true } }
            };
            await File.WriteAllTextAsync(Path.Combine(directory, "appsettings.json"), JsonSerializer.Serialize(settings));
            var environment = new Dictionary<string, string>
            {
                ["PROFILE"] = "/etc/profile",
                ["FEATURES__api__enabled"] = "true",
                ["DNS__cache_capacity"] = "0",
                ["ROUTE__typo"] = "true",
                ["TailscaleEnabled"] = "invalid"
            };
            if (prefixedOverride) environment["BOXFORGE_features__api__enabled"] = "true";
            var result = await RunCliAsync(["profile", "show", "--resolved"], environment, directory);

            Assert.That(result.ExitCode, Is.Zero, result.Error);
            var expected = prefixedOverride
                ? BoxForgeProfile.Default.ApplyOverrides(JsonNode.Parse("""{"features":{"api":{"enabled":true}}}""")!.AsObject())
                : BoxForgeProfile.Default;
            Assert.That(JsonNode.DeepEquals(JsonNode.Parse(result.Output), JsonNode.Parse(expected.ToResolvedJson())), Is.True);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunCliAsync(
        string[] arguments, Dictionary<string, string> environment, string? workingDirectory = null)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory ?? ""
        };
        // Project references share the test host's dependency set in this output directory.
        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add("--runtimeconfig");
        startInfo.ArgumentList.Add(Path.Combine(
            TestContext.CurrentContext.TestDirectory,
            "BoxForge.Tests.runtimeconfig.json"));
        startInfo.ArgumentList.Add("--depsfile");
        startInfo.ArgumentList.Add(Path.Combine(
            TestContext.CurrentContext.TestDirectory,
            "BoxForge.Tests.deps.json"));
        startInfo.ArgumentList.Add(typeof(GenerateCommandRunner).Assembly.Location);
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
        foreach (string environmentKey in startInfo.Environment.Keys.ToArray())
        {
            if (environmentKey.StartsWith("BOXFORGE_", StringComparison.OrdinalIgnoreCase))
            {
                startInfo.Environment.Remove(environmentKey);
            }
        }


        foreach (var (key, value) in environment) startInfo.Environment[key] = value;
        using var process = Process.Start(startInfo)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    private static IEnumerable<TestCaseData> InvalidCommands()
    {
        yield return new TestCaseData(new[] { "generate", "--profile" }, "参数缺少值: --profile");
        yield return new TestCaseData(new[] { "generate", "--profile=" }, "参数值不能为空: --profile");
        yield return new TestCaseData(new[] { "generate", "--profile=a", "--profile=b" }, "参数不能重复: --profile");
        yield return new TestCaseData(new[] { "profile", "show" }, "profile show 需要 --resolved。");
        yield return new TestCaseData(new[] { "profile", "show", "--resolved=true" }, "参数不接受值: --resolved");
        yield return new TestCaseData(new[] { "profile", "show", "--resolved", "--platform=macOS" }, "不支持的平台: macOS");
        yield return new TestCaseData(new[] { "profile", "show", "--resolved", "--input-dir=inputs" }, "未知参数: --input-dir=inputs");
        yield return new TestCaseData(new[] { "profile", "show", "--resolved", "--resolved" }, "参数不能重复: --resolved");
        yield return new TestCaseData(
            Array.Empty<string>(),
            "缺少 generate 子命令。");
        yield return new TestCaseData(
            new[] { "generate", "--platform" },
            "参数缺少值: --platform");
        yield return new TestCaseData(
            new[] { "generate", "--platform", "macOS" },
            "不支持的平台: macOS");
        yield return new TestCaseData(
            new[] { "generate", "--input-dir=a", "--input-dir=b" },
            "参数不能重复: --input-dir");
        yield return new TestCaseData(
            new[] { "generate", "--unknown=value" },
            "未知参数: --unknown=value");
    }
}
