using BoxForge.Engine;
using BoxForge.Exceptions;
using BoxForge.Models;
using BoxForge.Workflows;
using BoxForge.App;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;

namespace BoxForge.Tests;

[TestFixture]
public sealed class LocalGenerationWorkflowTests
{
    private const string OldContent = """
        {"experimental":{"cache_file":{"cache_id":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}}}
        """;
    private string temporaryDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        temporaryDirectory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"boxforge-workflow-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    [Test]
    public async Task ReadsYamlAndPublishesArtifactsReturnedByEngine()
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = System.IO.Path.Combine(
            temporaryDirectory,
            "output");
        const string yaml = "deliberately invalid yaml: [";
        await File.WriteAllTextAsync(
            System.IO.Path.Combine(inputDirectory, "sample.yaml"),
            yaml);
        var engine = new RecordingEngine(request => new ConversionBundle(
            request.Name,
            [
                new ConversionArtifact(
                    TargetPlatform.Android,
                    "android-content",
                    new string('a', 64)),
                new ConversionArtifact(
                    TargetPlatform.Linux,
                    "linux-content",
                    new string('b', 64))
            ]));
        var workflow = CreateWorkflow(engine);

        LocalGenerationSummary summary = await workflow.GenerateAsync(
            new LocalGenerationRequest(
                inputDirectory,
                outputDirectory,
                [TargetPlatform.Linux, TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.EqualTo(2));
            Assert.That(summary.Skipped, Is.Zero);
            Assert.That(summary.Failed, Is.Zero);
            Assert.That(summary.Discarded, Is.Zero);
            Assert.That(engine.Requests, Has.Count.EqualTo(1));
            Assert.That(engine.Requests[0].Name, Is.EqualTo("sample"));
            Assert.That(engine.Requests[0].ClashYaml, Is.EqualTo(yaml));
            Assert.That(
                engine.Requests[0].Platforms,
                Is.EqualTo(new[]
                {
                    TargetPlatform.Linux,
                    TargetPlatform.Android
                }));
            Assert.That(
                File.ReadAllText(GetOutputPath(
                    outputDirectory,
                    "sample",
                    TargetPlatform.Android)),
                Is.EqualTo("android-content"));
            Assert.That(
                File.ReadAllText(GetOutputPath(
                    outputDirectory,
                    "sample",
                    TargetPlatform.Linux)),
                Is.EqualTo("linux-content"));
        });
    }

    [Test]
    public async Task EngineFailureDiscardsStagingWithoutPublishingBatch()
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = CreateDirectory("output");
        await File.WriteAllTextAsync(
            System.IO.Path.Combine(inputDirectory, "a.yaml"),
            "first");
        await File.WriteAllTextAsync(
            System.IO.Path.Combine(inputDirectory, "b.yaml"),
            "second");
        string existingFile = OldConfig(outputDirectory);
        await File.WriteAllTextAsync(existingFile, OldContent);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(outputDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(existingFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var engine = new RecordingEngine(request =>
        {
            if (request.Name == "b")
            {
                throw new InvalidOperationException("simulated failure");
            }

            return new ConversionBundle(
                request.Name,
                [
                    new ConversionArtifact(
                        TargetPlatform.Android,
                        "new-content",
                        new string('c', 64))
                ]);
        });
        var workflow = CreateWorkflow(engine);

        LocalGenerationSummary summary = await workflow.GenerateAsync(
            new LocalGenerationRequest(
                inputDirectory,
                outputDirectory,
                [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.Zero);
            Assert.That(summary.Skipped, Is.Zero);
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.Discarded, Is.EqualTo(1));
            Assert.That(engine.Requests.Select(request => request.Name),
                Is.EqualTo(new[] { "a", "b" }));
            Assert.That(File.ReadAllText(existingFile), Is.EqualTo(OldContent));
            if (!OperatingSystem.IsWindows())
            {
                Assert.That(File.GetUnixFileMode(outputDirectory), Is.EqualTo(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
                Assert.That(File.GetUnixFileMode(existingFile), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            }
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
            Assert.That(
                File.Exists(GetOutputPath(
                    outputDirectory,
                    "a",
                    TargetPlatform.Android)),
                Is.False);
        });
    }

    [Test]
    public async Task DiscoversOnlyTopLevelYamlFilesInOrdinalFileNameOrder()
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = System.IO.Path.Combine(temporaryDirectory, "output");
        foreach (string name in new[] { "z.YaMl", "a.yaml", "B.YML", "ignored.txt", "ignored.yaml.bak" })
        {
            await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, name), name);
        }
        string nestedDirectory = System.IO.Path.Combine(inputDirectory, "nested");
        Directory.CreateDirectory(nestedDirectory);
        await File.WriteAllTextAsync(System.IO.Path.Combine(nestedDirectory, "nested.yaml"), "nested");
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Android, request.ClashYaml, new string('a', 64))]));

        LocalGenerationSummary summary = await CreateWorkflow(engine).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.EqualTo(3));
            Assert.That(summary.Failed, Is.Zero);
            Assert.That(engine.Requests.Select(request => request.Name), Is.EqualTo(new[] { "B", "a", "z" }));
            Assert.That(Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories), Has.Length.EqualTo(3));
        });
    }

    [Test]
    public async Task DuplicateStemsDiscardTheEntireBatchAndPreserveOldOutput()
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = CreateDirectory("output");
        foreach (string name in new[] { "good.yaml", "sample.yaml", "sample.yml" })
        {
            await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, name), "input");
        }
        string existingFile = OldConfig(outputDirectory);
        await File.WriteAllTextAsync(existingFile, OldContent);
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Android, "new", new string('a', 64))]));

        LocalGenerationSummary summary = await CreateWorkflow(engine).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.Zero);
            Assert.That(summary.Failed, Is.EqualTo(2));
            Assert.That(summary.Discarded, Is.EqualTo(1));
            Assert.That(engine.Requests.Select(request => request.Name), Is.EqualTo(new[] { "good" }));
            Assert.That(File.ReadAllText(existingFile), Is.EqualTo(OldContent));
            Assert.That(Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { existingFile }));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
        });
    }

    [TestCase("CON")]
    [TestCase("nul.txt")]
    [TestCase("COM1")]
    [TestCase("LPT²")]
    [TestCase("CONIN$")]
    [TestCase("foo ")]
    [TestCase("foo.")]
    [TestCase("bad:name")]
    [TestCase("line\nbreak")]
    [TestCase("overlong")]
    public async Task NonPortableConfigurationNamesDiscardBatchAndPreserveOldOutput(string name)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Creates names accepted by Linux but rejected by the cross-platform contract.");
            return;
        }
        if (name == "overlong") name = new string('a', 101);
        string input = CreateDirectory("input");
        string output = CreateDirectory("output");
        string invalidFile = System.IO.Path.Combine(input, name + ".yaml");
        await File.WriteAllTextAsync(invalidFile, "invalid-name");
        await File.WriteAllTextAsync(System.IO.Path.Combine(input, "good.yaml"), "valid");
        string oldFile = OldConfig(output);
        await File.WriteAllTextAsync(oldFile, OldContent);
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Windows, "new", "unused")]));
        var logger = new RecordingLogger<LocalGenerationWorkflow>();

        LocalGenerationSummary summary = await new LocalGenerationWorkflow(engine, logger).GenerateAsync(
            new LocalGenerationRequest(input, output, [TargetPlatform.Windows]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.Succeeded, Is.Zero);
            Assert.That(summary.Discarded, Is.EqualTo(1));
            Assert.That(engine.Requests.Select(request => request.Name), Is.EqualTo(new[] { "good" }));
            Assert.That(File.ReadAllText(invalidFile), Is.EqualTo("invalid-name"));
            Assert.That(File.ReadAllText(oldFile), Is.EqualTo(OldContent));
            Assert.That(Directory.GetFiles(output, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { oldFile }));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
            Assert.That(logger.Entries.Select(entry => entry.EventId.Id), Does.Contain(18));
        });
    }

    [TestCase("..yaml", false)]
    [TestCase("..yml", true)]
    [TestCase("...yaml", false)]
    [TestCase("...yaml", true)]
    [TestCase("...yml", true)]
    public async Task NavigationStemsDiscardEntireBatchAndPreserveExternalFiles(string fileName, bool existingOutput)
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = System.IO.Path.Combine(temporaryDirectory, "output");
        await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, fileName), "unsafe");
        await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, "good.yaml"), "valid");
        // The vulnerable path escapes the staging directory into its parent.
        string externalFile = System.IO.Path.Combine(CreateDirectory("Android"), "config.json");
        await File.WriteAllTextAsync(externalFile, "preserve-external");
        string existingFile = GetOutputPath(outputDirectory, "old", TargetPlatform.Android);
        if (existingOutput)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(existingFile)!);
            await File.WriteAllTextAsync(existingFile, OldContent);
        }
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Android, "new", new string('a', 64))]));
        var logger = new RecordingLogger<LocalGenerationWorkflow>();

        LocalGenerationSummary summary = await new LocalGenerationWorkflow(engine, logger).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.Zero);
            Assert.That(summary.Skipped, Is.Zero);
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.Discarded, Is.EqualTo(1));
            Assert.That(engine.Requests.Select(request => request.Name), Is.EqualTo(new[] { "good" }));
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("preserve-external"));
            Assert.That(logger.Entries.Select(entry => entry.EventId.Id), Does.Contain(18));
            Assert.That(logger.Entries.Select(entry => entry.EventId.Id), Does.Not.Contain(12));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
            Assert.That(Directory.Exists(outputDirectory), Is.EqualTo(existingOutput));
            if (existingOutput)
            {
                Assert.That(File.ReadAllText(existingFile), Is.EqualTo(OldContent));
                Assert.That(Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { existingFile }));
            }
        });
    }

    [TestCase("..")]
    [TestCase("../output-other")]
    [TestCase("absolute")]
    public async Task TransactionRejectsEscapingPathsBeforeWriting(string configName)
    {
        string outputDirectory = CreateDirectory("output");
        using var transaction = new OutputTransaction(outputDirectory, NullLogger<LocalGenerationWorkflow>.Instance);
        string outsideDirectory = configName switch
        {
            ".." => temporaryDirectory,
            "absolute" => CreateDirectory("absolute"),
            _ => System.IO.Path.Combine(temporaryDirectory, "output-other")
        };
        string unsafeName = configName switch
        {
            ".." => "..",
            "absolute" => outsideDirectory,
            _ => System.IO.Path.Combine("..", System.IO.Path.GetFileName(outsideDirectory))
        };
        string externalFile = System.IO.Path.Combine(outsideDirectory, "Android", "config.json");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(externalFile)!);
        File.WriteAllText(externalFile, "preserve-external");

        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.StageAsync(
            unsafeName, new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(externalFile), Is.EqualTo("preserve-external"));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
            Assert.That(Directory.GetFileSystemEntries(outputDirectory), Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UncommittedArtifactsDoNotCreateOutputParents(bool cancelCommit)
    {
        string parent = System.IO.Path.Combine(temporaryDirectory, "new-parent");
        string output = System.IO.Path.Combine(parent, "output");
        using (var transaction = new OutputTransaction(output, NullLogger.Instance))
        {
            Assert.That(await transaction.StageAsync("sample",
                new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None), Is.True);
            Assert.That(Directory.Exists(parent), Is.False);
            if (cancelCommit)
                await Assert.ThrowsAsync<OperationCanceledException>(() => transaction.CommitAsync(new CancellationToken(true)));
        }
        Assert.That(Directory.Exists(parent), Is.False);
    }

    [Test]
    public async Task UnchangedCommitDoesNotCreateAStagingDirectory()
    {
        string output = CreateDirectory("output");
        string existing = GetOutputPath(output, "sample", TargetPlatform.Android);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(existing)!);
        File.WriteAllText(existing, OldContent);
        DateTime written = File.GetLastWriteTimeUtc(existing);
        using var transaction = new OutputTransaction(output, NullLogger.Instance);
        Assert.That(await transaction.StageAsync("sample",
            new ConversionArtifact(TargetPlatform.Android, OldContent, "unused"), CancellationToken.None), Is.False);
        Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
        await transaction.CommitAsync();
        Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
        Assert.That(File.GetLastWriteTimeUtc(existing), Is.EqualTo(written));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task RejectsOutputThatPhysicallyEqualsOrContainsInput(bool ancestor, bool throughSymbolicLink)
    {
        string parentDirectory = CreateDirectory("parent");
        string inputDirectory = System.IO.Path.Combine(parentDirectory, "input");
        Directory.CreateDirectory(inputDirectory);
        string inputFile = System.IO.Path.Combine(inputDirectory, "sample.yaml");
        await File.WriteAllTextAsync(inputFile, "preserve-input");
        string outputDirectory = ancestor ? parentDirectory : inputDirectory;
        if (throughSymbolicLink)
        {
            string link = System.IO.Path.Combine(temporaryDirectory, "output-link");
            try
            {
                Directory.CreateSymbolicLink(link, outputDirectory);
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or UnauthorizedAccessException)
            {
                Assert.Ignore($"Creating symbolic links is unavailable: {ex.Message}");
            }
            outputDirectory = link;
        }
        var engine = new RecordingEngine(_ => throw new AssertionException("Unsafe paths must be rejected before conversion"));

        LocalGenerationSummary summary = await CreateWorkflow(engine).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.Zero);
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(engine.Requests, Is.Empty);
            Assert.That(File.ReadAllText(inputFile), Is.EqualTo("preserve-input"));
        });
    }

    [TestCase("direct")]
    [TestCase("relative")]
    [TestCase("chain")]
    [TestCase("directory-alias")]
    [TestCase("directory-parent")]
    [TestCase("safe-sibling")]
    public async Task InputFileLinksCannotLoseTheirSourceDuringOutputReplacement(string linkKind)
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = CreateDirectory("output");
        bool unsafeTarget = linkKind != "safe-sibling";
        string sourceDirectory = unsafeTarget ? outputDirectory : CreateDirectory("output-other");
        string sourceFile = System.IO.Path.Combine(sourceDirectory, "source.yaml");
        await File.WriteAllTextAsync(sourceFile, "preserve-source");
        string oldFile = OldConfig(outputDirectory);
        await File.WriteAllTextAsync(oldFile, OldContent);
        await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, "a-good.yaml"), "valid");
        string inputLink = System.IO.Path.Combine(inputDirectory, "sample.yaml");
        string linkTarget = sourceFile;
        try
        {
            if (linkKind == "relative")
            {
                linkTarget = System.IO.Path.GetRelativePath(inputDirectory, sourceFile);
            }
            else if (linkKind == "chain")
            {
                linkTarget = System.IO.Path.Combine(temporaryDirectory, "source-link");
                File.CreateSymbolicLink(linkTarget, sourceFile);
            }
            else if (linkKind == "directory-alias")
            {
                string alias = System.IO.Path.Combine(temporaryDirectory, "output-alias");
                Directory.CreateSymbolicLink(alias, outputDirectory);
                linkTarget = System.IO.Path.Combine(alias, "source.yaml");
            }
            if (linkKind == "directory-parent")
            {
                string child = System.IO.Path.Combine(outputDirectory, "child");
                Directory.CreateDirectory(child);
                string alias = System.IO.Path.Combine(temporaryDirectory, "output-alias");
                Directory.CreateSymbolicLink(alias, child);
                linkTarget = System.IO.Path.Combine(alias, "..", "source.yaml");
            }
            File.CreateSymbolicLink(inputLink, linkTarget);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or UnauthorizedAccessException)
        {
            Assert.Ignore($"Creating symbolic links is unavailable: {ex.Message}");
        }
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Android, "new", new string('a', 64))]));
        var logger = new RecordingLogger<LocalGenerationWorkflow>();

        LocalGenerationSummary summary = await new LocalGenerationWorkflow(engine, logger).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.EqualTo(unsafeTarget ? 0 : 2));
            Assert.That(summary.Failed, Is.EqualTo(unsafeTarget ? 1 : 0));
            Assert.That(summary.Skipped, Is.Zero);
            Assert.That(summary.Discarded, Is.Zero);
            Assert.That(engine.Requests, Has.Count.EqualTo(unsafeTarget ? 0 : 2));
            Assert.That(File.ReadAllText(sourceFile), Is.EqualTo("preserve-source"));
            Assert.That(File.ReadAllText(inputLink), Is.EqualTo("preserve-source"));
            Assert.That(new FileInfo(inputLink).LinkTarget, Is.EqualTo(linkTarget));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
            if (unsafeTarget)
            {
                Assert.That(File.ReadAllText(oldFile), Is.EqualTo(OldContent));
                Assert.That(Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories),
                    Is.EquivalentTo(new[] { sourceFile, oldFile }));
                Assert.That(logger.Entries.Select(entry => entry.EventId.Id), Does.Contain(19));
            }
            else
            {
                Assert.That(File.ReadAllText(GetOutputPath(outputDirectory, "sample", TargetPlatform.Android)), Is.EqualTo("new"));
            }
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task RealCliKeepsOutputPrivateUnderPermissiveUmaskWhenReplacingOutput(bool fileSetChanged, bool customModes)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Linux umask and Unix permission regression.");
            return;
        }

        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // Parent permissions must not conceal an output tree that accidentally becomes public.
        File.SetUnixFileMode(temporaryDirectory, privateDirectory
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = System.IO.Path.Combine(temporaryDirectory, "output");
        string source = System.IO.Path.Combine(inputDirectory, "sample.yaml");
        const string yaml = """
            proxies:
              - name: permission-test
                type: ss
                server: first.example.com
                port: 443
                cipher: aes-128-gcm
                password: test-only
            """;
        await File.WriteAllTextAsync(source, yaml);
        string configPath = GetOutputPath(outputDirectory, "sample", TargetPlatform.Linux);
        string[] directories =
        [
            outputDirectory,
            System.IO.Path.Combine(outputDirectory, "sample"),
            System.IO.Path.GetDirectoryName(configPath)!
        ];

        await RunCliAsync();
        UnixFileMode sharedDirectory = privateDirectory | UnixFileMode.GroupExecute;
        UnixFileMode[] expectedDirectories = customModes
            ? [sharedDirectory, sharedDirectory | UnixFileMode.GroupRead, sharedDirectory]
            : [privateDirectory, privateDirectory, privateDirectory];
        UnixFileMode expectedFile = privateFile | (customModes ? UnixFileMode.GroupRead : 0);
        foreach (string directory in directories)
        {
            Assert.That(File.GetUnixFileMode(directory), Is.EqualTo(privateDirectory), directory);
        }
        for (int index = 0; index < directories.Length; index++)
            File.SetUnixFileMode(directories[index], expectedDirectories[index]);
        Assert.That(File.GetUnixFileMode(configPath), Is.EqualTo(privateFile), configPath);
        File.SetUnixFileMode(configPath, expectedFile);
        string previous = await File.ReadAllTextAsync(configPath);
        string staleFile = GetOutputPath(outputDirectory, "stale", TargetPlatform.Linux);
        if (fileSetChanged)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(staleFile)!);
            await File.WriteAllTextAsync(staleFile, OldContent);
        }
        else
            await File.WriteAllTextAsync(source, yaml.Replace("first.example.com", "second.example.com", StringComparison.Ordinal));

        await RunCliAsync();
        for (int index = 0; index < directories.Length; index++)
            Assert.That(File.GetUnixFileMode(directories[index]), Is.EqualTo(expectedDirectories[index]), directories[index]);
        Assert.That(File.GetUnixFileMode(configPath), Is.EqualTo(expectedFile), configPath);
        Assert.That(File.Exists(staleFile), Is.False);
        Assert.That(File.ReadAllText(configPath), fileSetChanged ? Is.EqualTo(previous) : Is.Not.EqualTo(previous));
        Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.*"), Is.Empty);

        async Task RunCliAsync()
        {
            var startInfo = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string argument in new[]
            {
                "-c", "umask 022; exec \"$@\"", "boxforge-permission-test", "dotnet", "exec",
                "--runtimeconfig", System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "BoxForge.Tests.runtimeconfig.json"),
                "--depsfile", System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "BoxForge.Tests.deps.json"),
                typeof(GenerateCommandRunner).Assembly.Location,
                "generate", "--input-dir", inputDirectory, "--output-dir", outputDirectory, "--platform", "Linux"
            })
                startInfo.ArgumentList.Add(argument);
            foreach (string key in startInfo.Environment.Keys.ToArray())
            {
                if (key.StartsWith("BOXFORGE_", StringComparison.OrdinalIgnoreCase))
                    startInfo.Environment.Remove(key);
            }
            using var process = Process.Start(startInfo)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                Assert.That(process.ExitCode, Is.Zero, await output + await error);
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
    }

    [TestCase("cache.db")]
    [TestCase("tailscale/state")]
    [TestCase("notes.txt")]
    [TestCase("manual/Android/config.json")]
    [TestCase("profile")]
    [TestCase("link")]
    public async Task RefusesToReplaceMixedOutputOrActiveProfile(string entry)
    {
        string input = CreateDirectory("input");
        string output = CreateDirectory("output");
        await File.WriteAllTextAsync(System.IO.Path.Combine(input, "sample.yaml"), "input");
        string path = entry == "profile" ? OldConfig(output) : System.IO.Path.Combine(output, entry);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (entry == "link")
        {
            if (OperatingSystem.IsWindows()) Assert.Ignore("Requires symbolic link permission");
            Directory.CreateSymbolicLink(path, input);
        }
        else await File.WriteAllTextAsync(path, "preserved");
        var engine = new RecordingEngine(_ => throw new InvalidOperationException());
        var summary = await CreateWorkflow(engine).GenerateAsync(
            new LocalGenerationRequest(input, output, [TargetPlatform.Android])
            { ProfilePath = entry == "profile" ? path : null });
        Assert.That(summary.Failed, Is.EqualTo(1));
        Assert.That(engine.Requests, Is.Empty);
        if (entry == "link") Assert.That(new DirectoryInfo(path).LinkTarget, Is.EqualTo(input));
        else Assert.That(File.ReadAllText(path), Is.EqualTo("preserved"));
    }

    [Test]
    public async Task SinglePlatformUpdateRetainsOtherPlatformsAndRemovesOnlySelectedStaleConfigs()
    {
        string input = CreateDirectory("input");
        string output = CreateDirectory("output");
        await File.WriteAllTextAsync(System.IO.Path.Combine(input, "sample.yaml"), "input");
        string old = OldConfig(output);
        await File.WriteAllTextAsync(old, OldContent);
        string retained = GetOutputPath(output, "old", TargetPlatform.Windows);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(retained)!);
        await File.WriteAllTextAsync(retained, "retained");
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Android, "new", "unused")]));
        var summary = await CreateWorkflow(engine).GenerateAsync(new(input, output, [TargetPlatform.Android]));
        Assert.That(summary.Succeeded, Is.EqualTo(1));
        Assert.That(summary.Removed, Is.EqualTo(1));
        Assert.That(File.Exists(old), Is.False);
        Assert.That(File.ReadAllText(retained), Is.EqualTo("retained"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UnchangedArtifactsKeepOutputUnlessItContainsStaleFiles(bool hasStaleFile)
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = CreateDirectory("output");
        await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, "sample.yaml"), "input");
        string existingFile = GetOutputPath(outputDirectory, "sample", TargetPlatform.Android);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(existingFile)!);
        await File.WriteAllTextAsync(existingFile, OldContent);
        string emptyDirectory = System.IO.Path.Combine(outputDirectory, "directory-marker");
        Directory.CreateDirectory(emptyDirectory);
        string staleFile = GetOutputPath(outputDirectory, "stale", TargetPlatform.Android);
        if (hasStaleFile)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(staleFile)!);
            await File.WriteAllTextAsync(staleFile, OldContent);
        }
        var engine = new RecordingEngine(request => new ConversionBundle(request.Name,
            [new ConversionArtifact(TargetPlatform.Android, OldContent, new string('a', 64))]));

        LocalGenerationSummary summary = await CreateWorkflow(engine).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Succeeded, Is.Zero);
            Assert.That(summary.Skipped, Is.EqualTo(1));
            Assert.That(summary.Failed, Is.Zero);
            Assert.That(File.ReadAllText(existingFile), Is.EqualTo(OldContent));
            Assert.That(File.Exists(staleFile), Is.False);
            Assert.That(summary.Removed, Is.EqualTo(hasStaleFile ? 1 : 0));
            Assert.That(Directory.Exists(emptyDirectory), Is.EqualTo(!hasStaleFile));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
        });
    }

    [Test]
    public async Task CancellationDiscardsStagedArtifactsAndPreservesOldOutput()
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = CreateDirectory("output");
        await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, "a.yaml"), "first");
        await File.WriteAllTextAsync(System.IO.Path.Combine(inputDirectory, "b.yaml"), "second");
        string existingFile = OldConfig(outputDirectory);
        await File.WriteAllTextAsync(existingFile, OldContent);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(outputDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(existingFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        using var cancellation = new CancellationTokenSource();
        var engine = new RecordingEngine(request =>
        {
            if (request.Name == "b")
            {
                cancellation.Cancel();
            }
            return new ConversionBundle(request.Name,
                [new ConversionArtifact(TargetPlatform.Android, "new", new string('a', 64))]);
        });

        await Assert.CatchAsync<OperationCanceledException>(() => CreateWorkflow(engine).GenerateAsync(
            new LocalGenerationRequest(inputDirectory, outputDirectory, [TargetPlatform.Android]), cancellation.Token));

        Assert.Multiple(() =>
        {
            Assert.That(engine.Requests.Select(request => request.Name), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(File.ReadAllText(existingFile), Is.EqualTo(OldContent));
            if (!OperatingSystem.IsWindows())
            {
                Assert.That(File.GetUnixFileMode(outputDirectory), Is.EqualTo(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
                Assert.That(File.GetUnixFileMode(existingFile), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            }
            Assert.That(Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { existingFile }));
            Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.boxforge-*"), Is.Empty);
        });
    }

    [Test]
    public async Task PlatformFailureUsesPlatformSpecificLogEvent()
    {
        string inputDirectory = CreateDirectory("input");
        string outputDirectory = System.IO.Path.Combine(
            temporaryDirectory,
            "output");
        await File.WriteAllTextAsync(
            System.IO.Path.Combine(inputDirectory, "sample.yaml"),
            "input");
        var engine = new RecordingEngine(_ =>
            throw new BoxForgePlatformConversionException(
                TargetPlatform.Linux,
                new InvalidOperationException("simulated platform failure")));
        var logger = new RecordingLogger<LocalGenerationWorkflow>();
        var workflow = new LocalGenerationWorkflow(engine, logger);

        LocalGenerationSummary summary = await workflow.GenerateAsync(
            new LocalGenerationRequest(
                inputDirectory,
                outputDirectory,
                [TargetPlatform.Android, TargetPlatform.Linux]));

        Assert.Multiple(() =>
        {
            Assert.That(summary.Failed, Is.EqualTo(2));
            Assert.That(
                logger.Entries.Select(entry => entry.EventId.Id),
                Does.Contain(13));
            Assert.That(
                logger.Entries.Select(entry => entry.EventId.Id),
                Does.Not.Contain(11));
            Assert.That(
                logger.Entries.Single(entry => entry.EventId.Id == 13).Message,
                Does.Contain("[Linux]"));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PublicationFailureRestoresOldOutputOrPreservesBackupAndBothErrors(bool restorationFails)
    {
        string output = CreateDirectory("output");
        File.WriteAllText(System.IO.Path.Combine(output, "old.txt"), "old");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(System.IO.Path.Combine(output, "old.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var publishError = new IOException("publish failed");
        var restoreError = new UnauthorizedAccessException("restore failed");
        int moves = 0;
        string? backup = null;
        string? staging = null;
        void Move(string source, string destination)
        {
            moves++;
            if (moves == 1) backup = destination;
            if (moves == 2)
            {
                staging = source;
                throw publishError;
            }
            if (moves == 3 && restorationFails) throw restoreError;
            Directory.Move(source, destination);
        }

        using var transaction = new OutputTransaction(output, NullLogger<LocalGenerationWorkflow>.Instance, Move);
        await transaction.StageAsync("sample", new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None);

        if (restorationFails)
        {
            var error = await Assert.ThrowsAsync<AggregateException>(() => transaction.CommitAsync());
            Assert.Multiple(() =>
            {
                Assert.That(error!.InnerExceptions, Is.EqualTo(new Exception[] { publishError, restoreError }));
                Assert.That(error.Message, Does.Contain(backup!));
                Assert.That(File.ReadAllText(System.IO.Path.Combine(backup!, "old.txt")), Is.EqualTo("old"));
                Assert.That(Directory.Exists(output), Is.False);
            });
        }
        else
        {
            Assert.That(await Assert.ThrowsAsync<IOException>(() => transaction.CommitAsync()),
                Is.SameAs(publishError));
            Assert.That(File.ReadAllText(System.IO.Path.Combine(output, "old.txt")), Is.EqualTo("old"));
            Assert.That(Directory.Exists(backup), Is.False);
        }
        Assert.That(File.ReadAllText(GetOutputPath(staging!, "sample", TargetPlatform.Android)), Is.EqualTo("new"));
        if (!OperatingSystem.IsWindows())
        {
            string preserved = restorationFails ? backup! : output;
            Assert.That(File.GetUnixFileMode(preserved), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            Assert.That(File.GetUnixFileMode(System.IO.Path.Combine(preserved, "old.txt")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }
    }

    [TestCase("cycle")]
    [TestCase("parent-cycle")]
    [TestCase("dot-self-cycle")]
    [TestCase("parent-self-cycle")]
    [TestCase("deep-chain")]
    [TestCase("repeated-expansion")]
    [TestCase("repeated-safe-link")]
    public void PhysicalPathResolutionIsBoundedAndAllowsRepeatedSafeLinks(string kind)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix symbolic link regression.");
            return;
        }

        string input = CreateDirectory("input");
        File.WriteAllText(System.IO.Path.Combine(input, "sample.yaml"), "source");
        string alias = System.IO.Path.Combine(temporaryDirectory, "alias");
        string path = alias;
        switch (kind)
        {
            case "dot-self-cycle":
                Directory.CreateSymbolicLink(alias, "./alias");
                break;
            case "parent-self-cycle":
                Directory.CreateSymbolicLink(alias, $"../{System.IO.Path.GetFileName(temporaryDirectory)}/alias");
                break;
            case "cycle":
                Directory.CreateSymbolicLink(alias, "other");
                Directory.CreateSymbolicLink(System.IO.Path.Combine(temporaryDirectory, "other"), "alias");
                break;
            case "parent-cycle":
                Directory.CreateSymbolicLink(alias, "other/child");
                Directory.CreateSymbolicLink(System.IO.Path.Combine(temporaryDirectory, "other"), "alias/parent");
                break;
            case "deep-chain":
                for (int index = 0; index < 70; index++)
                    Directory.CreateSymbolicLink(System.IO.Path.Combine(temporaryDirectory, $"link{index}"),
                        index == 69 ? input : $"link{index + 1}");
                path = System.IO.Path.Combine(temporaryDirectory, "link0");
                break;
            case "repeated-expansion":
                Directory.CreateSymbolicLink(System.IO.Path.Combine(temporaryDirectory, "link0"), ".");
                for (int index = 1; index < 16; index++)
                    Directory.CreateSymbolicLink(System.IO.Path.Combine(temporaryDirectory, $"link{index}"),
                        $"link{index - 1}/link{index - 1}");
                path = System.IO.Path.Combine(temporaryDirectory, "link15");
                break;
            case "repeated-safe-link":
                Directory.CreateSymbolicLink(alias, input);
                path = System.IO.Path.Combine(alias, "..", "alias");
                break;
        }

        string output = System.IO.Path.Combine(temporaryDirectory, "output");
        if (kind == "repeated-safe-link")
        {
            Assert.That(InputDiscovery.Find(path, output, NullLogger.Instance)!.Files,
                Is.EqualTo(new[] { System.IO.Path.Combine(input, "sample.yaml") }));
        }
        else
        {
            Assert.That(Assert.Throws<IOException>(() => InputDiscovery.Find(path, output, NullLogger.Instance))!.Message,
                Does.Contain(kind is "deep-chain" or "repeated-expansion" ? "64 次展开上限" : "存在循环"));
            Assert.That(Directory.Exists(output), Is.False);
        }
        Assert.That(File.ReadAllText(System.IO.Path.Combine(input, "sample.yaml")), Is.EqualTo("source"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadOnlyTransactionDirectoriesAreCleanedWithoutChangingPreservedTrees(bool publicationFails)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix directory permission regression.");
            return;
        }

        const UnixFileMode readOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        const UnixFileMode writable = readOnly | UnixFileMode.UserWrite;
        string output = CreateDirectory("output");
        string oldFile = GetOutputPath(output, "sample", TargetPlatform.Android);
        string leaf = System.IO.Path.GetDirectoryName(oldFile)!;
        Directory.CreateDirectory(leaf);
        File.WriteAllText(oldFile, "old");
        string external = CreateDirectory("external");
        string sentinel = System.IO.Path.Combine(external, "sentinel");
        File.WriteAllText(sentinel, "preserve");
        Directory.CreateSymbolicLink(System.IO.Path.Combine(output, "external-link"), external);
        foreach (string directory in new[] { output, System.IO.Path.Combine(output, "sample"), leaf, external })
            File.SetUnixFileMode(directory, readOnly);

        try
        {
            var logger = new RecordingLogger<LocalGenerationWorkflow>();
            int moves = 0;
            void Move(string source, string destination)
            {
                if (++moves == 2 && publicationFails) throw new IOException("publish failed");
                Directory.Move(source, destination);
            }
            using (var transaction = new OutputTransaction(output, logger, Move))
            {
                await transaction.StageAsync("sample", new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None);
                if (publicationFails) await Assert.ThrowsAsync<IOException>(() => transaction.CommitAsync());
                else await transaction.CommitAsync();
            }

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(oldFile), Is.EqualTo(publicationFails ? "old" : "new"));
                if (!OperatingSystem.IsWindows())
                {
                    Assert.That(File.GetUnixFileMode(output), Is.EqualTo(readOnly));
                    Assert.That(File.GetUnixFileMode(leaf), Is.EqualTo(readOnly));
                    Assert.That(File.GetUnixFileMode(external), Is.EqualTo(readOnly));
                }
                Assert.That(File.ReadAllText(sentinel), Is.EqualTo("preserve"));
                Assert.That(Directory.GetDirectories(temporaryDirectory, ".output.*"), Is.Empty);
                Assert.That(logger.Entries, Is.Empty);
            });
        }
        finally
        {
            foreach (string directory in new[] { output, System.IO.Path.Combine(output, "sample"), leaf, external })
                File.SetUnixFileMode(directory, writable);
        }
    }

    [Test]
    public async Task TransactionScanDoesNotRequireReadAccessToOutputParent()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix directory permission regression.");
            return;
        }

        string parent = CreateDirectory("write-only-parent");
        string output = System.IO.Path.Combine(parent, "output");
        var logger = new RecordingLogger<LocalGenerationWorkflow>();
        File.SetUnixFileMode(parent, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var transaction = new OutputTransaction(output, logger);
            await transaction.StageAsync("sample", new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None);
            await transaction.CommitAsync();
            Assert.That(File.ReadAllText(GetOutputPath(output, "sample", TargetPlatform.Android)), Is.EqualTo("new"));
            Assert.That(logger.Entries.Select(entry => entry.EventId.Id), Does.Contain(21));
        }
        finally
        {
            File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Test]
    public async Task ExistingTransactionDirectoriesAreReportedAndRetained()
    {
        string staging = CreateDirectory($".output.boxforge-{Guid.NewGuid():N}");
        string backup = CreateDirectory($".output.backup-{Guid.NewGuid():N}");
        CreateDirectory(".output.backup-unrelated");
        CreateDirectory($".other.boxforge-{Guid.NewGuid():N}");
        File.WriteAllText(System.IO.Path.Combine(staging, "partial"), "partial");
        File.WriteAllText(System.IO.Path.Combine(backup, "old"), "only-copy");
        var logger = new RecordingLogger<LocalGenerationWorkflow>();
        string output = System.IO.Path.Combine(temporaryDirectory, "output");
        using (var transaction = new OutputTransaction(output, logger))
        {
            await transaction.StageAsync("sample", new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None);
            await transaction.CommitAsync();
        }

        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries, Has.Count.EqualTo(2));
            Assert.That(logger.Entries.All(entry => entry.EventId.Id == 20), Is.True);
            Assert.That(logger.Entries.Any(entry => entry.Message.Contains(staging, StringComparison.Ordinal)), Is.True);
            Assert.That(logger.Entries.Any(entry => entry.Message.Contains(backup, StringComparison.Ordinal)), Is.True);
            Assert.That(File.ReadAllText(System.IO.Path.Combine(staging, "partial")), Is.EqualTo("partial"));
            Assert.That(File.ReadAllText(System.IO.Path.Combine(backup, "old")), Is.EqualTo("only-copy"));
            Assert.That(File.ReadAllText(GetOutputPath(output, "sample", TargetPlatform.Android)), Is.EqualTo("new"));
        });
    }

    [Test]
    public async Task RealDirectoryMoveFailureRestoresExistingOutput()
    {
        string output = CreateDirectory("output");
        File.WriteAllText(System.IO.Path.Combine(output, "old.txt"), "old");
        void Move(string source, string destination)
        {
            if (destination == output && System.IO.Path.GetFileName(source).Contains(".boxforge-", StringComparison.Ordinal))
                Directory.Delete(source, recursive: true);
            Directory.Move(source, destination);
        }
        using var transaction = new OutputTransaction(output, NullLogger<LocalGenerationWorkflow>.Instance, Move);
        await transaction.StageAsync("sample", new ConversionArtifact(TargetPlatform.Android, "new", "unused"), CancellationToken.None);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => transaction.CommitAsync());
        Assert.That(File.ReadAllText(System.IO.Path.Combine(output, "old.txt")), Is.EqualTo("old"));
        Assert.That(Directory.GetDirectories(temporaryDirectory), Is.EqualTo(new[] { output }));
    }

    [Test]
    public async Task UnexpectedWorkflowFailureDoesNotInventBatchStatistics()
    {
        var logger = new RecordingLogger<GenerateCommandRunner>();
        var runner = new GenerateCommandRunner(CreateWorkflow(
            new RecordingEngine(_ => throw new AssertionException("No conversion expected"))), logger);
        int exitCode = await runner.RunAsync(new LocalGenerationRequest(
            "invalid\0path", temporaryDirectory, [TargetPlatform.Android]));
        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(GenerateCommandRunner.FailureExitCode));
            Assert.That(logger.Entries.Any(entry => entry.Message.Contains("本地批量生成失败", StringComparison.Ordinal)), Is.True);
            Assert.That(logger.Entries.All(entry => !entry.Message.Contains("共 ", StringComparison.Ordinal)), Is.True);
        });
    }

    private static string OldConfig(string output)
    {
        string path = GetOutputPath(output, "old", TargetPlatform.Android);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        return path;
    }

    private string CreateDirectory(string name)
    {
        string path = System.IO.Path.Combine(temporaryDirectory, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string GetOutputPath(
        string outputDirectory,
        string name,
        TargetPlatform platform) =>
        System.IO.Path.Combine(
            outputDirectory,
            name,
            platform.ToString(),
            "config.json");

    private static LocalGenerationWorkflow CreateWorkflow(
        IBoxForgeEngine engine) =>
        new(
            engine,
            NullLogger<LocalGenerationWorkflow>.Instance);

    private sealed class RecordingEngine(
        Func<ConversionRequest, ConversionBundle> convert) : IBoxForgeEngine
    {
        public List<ConversionRequest> Requests { get; } = [];

        public Task<ConversionBundle> ConvertAsync(
            ConversionRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(convert(request));
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogEntry(
                eventId,
                formatter(state, exception)));
        }
    }

    private sealed record LogEntry(EventId EventId, string Message);
}
