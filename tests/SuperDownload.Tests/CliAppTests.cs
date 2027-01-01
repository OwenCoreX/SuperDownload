using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Cli;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.ConsoleApp.Updates;
using SuperDownload.Core.Persistence;

namespace SuperDownload.Tests;

[TestClass]
public sealed class CliAppTests
{
    private static ConsoleStrings EnStrings => ConsoleStrings.FromLanguage("en-us");
    private static ConsoleStrings ZhStrings => ConsoleStrings.FromLanguage("zh-cn");

    [TestMethod]
    public async Task HelpAndVersion_ReturnSuccess()
    {
        var settings = new ConsoleAppSettings();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int helpCode = await CliApp.RunAsync(["--help"], settings, EnStrings, output: stdout, error: stderr);
        Assert.AreEqual(AppExitCodes.Success, helpCode);
        StringAssert.Contains(stdout.ToString(), "download");
        StringAssert.Contains(stdout.ToString(), "resume");
        StringAssert.Contains(stdout.ToString(), "config");

        var verOut = new StringWriter();
        int versionCode = await CliApp.RunAsync(["--version"], settings, EnStrings, output: verOut, error: stderr);
        Assert.AreEqual(AppExitCodes.Success, versionCode);
        Assert.IsFalse(string.IsNullOrWhiteSpace(verOut.ToString()));
    }

    [TestMethod]
    public async Task UnknownOption_ReturnsInvalidInputExitCode()
    {
        var settings = new ConsoleAppSettings();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int code = await CliApp.RunAsync(["download", "--definitely-unknown-option", "https://example.com/a.zip"], settings, EnStrings, output: stdout, error: stderr);
        Assert.AreEqual(AppExitCodes.InvalidInput, code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(stderr.ToString()));
    }

    [TestMethod]
    public async Task OverwriteAndConflictingConflictMode_ReturnsInvalidInput()
    {
        var settings = new ConsoleAppSettings();

        foreach (string conflictingMode in new[] { "keep", "ask" })
        {
            var stderr = new StringWriter();
            bool invoked = false;
            var deps = new CliRuntimeDependencies
            {
                DownloadExecutor = _ =>
                {
                    invoked = true;
                    return Task.FromResult(AppExitCodes.Success);
                }
            };

            int code = await CliApp.RunAsync(
                ["download", "--overwrite", "--conflict", conflictingMode, "https://example.com/a.zip"],
                settings,
                EnStrings,
                deps,
                new StringWriter(),
                stderr);

            Assert.AreEqual(AppExitCodes.InvalidInput, code);
            Assert.IsFalse(invoked);
            StringAssert.Contains(stderr.ToString(), "--overwrite");
        }

        // `--overwrite --conflict overwrite` is semantically consistent and should succeed.
        CliDownloadRequest? captured = null;
        var okDeps = new CliRuntimeDependencies
        {
            DownloadExecutor = req =>
            {
                captured = req;
                return Task.FromResult(AppExitCodes.Success);
            }
        };
        int okCode = await CliApp.RunAsync(
            ["download", "--overwrite", "--conflict", "overwrite", "https://example.com/a.zip"],
            settings,
            EnStrings,
            okDeps,
            new StringWriter(),
            new StringWriter());

        Assert.AreEqual(AppExitCodes.Success, okCode);
        Assert.IsNotNull(captured);
        Assert.IsTrue(captured.OverwriteExisting);
        Assert.AreEqual("overwrite", captured.EffectiveSettings.RedownloadConflict);
    }

    [TestMethod]
    public async Task DownloadWithCurlPassthrough_AppliesStrictPrecedence_CliOverCurlOverConfig()
    {
        var baseSettings = new ConsoleAppSettings
        {
            SaveDirectory = "/config-dir",
            RedownloadConflict = "ask",
            Download = new DownloadSettings
            {
                UserAgent = "ConfigUA",
                Referer = "https://config.ref/",
                MaxBytesPerSecond = 1024
            }
        };

        CliDownloadRequest? captured = null;
        var deps = new CliRuntimeDependencies
        {
            DownloadExecutor = req =>
            {
                captured = req;
                return Task.FromResult(AppExitCodes.Success);
            }
        };

        int code = await CliApp.RunAsync(
            [
                "download",
                "-d", "/cli-dir",
                "-o", "custom.bin",
                "-A", "CliUA",
                "-H", "X-Shared: from-cli",
                "--limit-rate", "10M",
                "--mirror", "https://mirror2.example.com/a.zip",
                "--hash", "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                "-k",
                "-q",
                "--",
                "curl",
                "-A", "CurlUA",
                "-e", "https://curl.ref/",
                "-b", "sid=curl123",
                "-H", "X-Shared: from-curl",
                "-H", "X-Curl-Only: yes",
                "https://example.com/a.zip"
            ],
            baseSettings,
            EnStrings,
            deps,
            new StringWriter(),
            new StringWriter());

        Assert.AreEqual(AppExitCodes.Success, code);
        Assert.IsNotNull(captured);
        Assert.AreEqual("https://example.com/a.zip", captured.TargetUrl);
        Assert.AreEqual("/cli-dir", captured.EffectiveSettings.SaveDirectory);
        Assert.AreEqual("custom.bin", captured.OutputFileName);
        Assert.AreEqual("CliUA", captured.EffectiveSettings.Download.UserAgent);
        Assert.AreEqual("https://curl.ref/", captured.EffectiveSettings.Download.Referer);
        Assert.AreEqual("sid=curl123", captured.EffectiveSettings.Download.Cookie);
        Assert.AreEqual("from-cli", captured.EffectiveSettings.Download.CustomHeaders["X-Shared"]);
        Assert.AreEqual("yes", captured.EffectiveSettings.Download.CustomHeaders["X-Curl-Only"]);
        Assert.AreEqual(10L * 1024 * 1024, captured.EffectiveSettings.Download.MaxBytesPerSecond);
        Assert.IsTrue(captured.EffectiveSettings.Download.AllowInsecureTls);
        Assert.IsTrue(captured.Quiet);
        Assert.IsNotNull(captured.ExpectedHash);
        Assert.AreEqual("SHA256", captured.ExpectedHash.Algorithm);
        CollectionAssert.Contains((System.Collections.ICollection)captured.Mirrors, "https://mirror2.example.com/a.zip");
    }

    [TestMethod]
    public async Task InvalidDownloadOptionValues_ReturnInvalidInput()
    {
        var settings = new ConsoleAppSettings();
        string[][] invalidCases =
        [
            ["download", "--limit-rate", "not-a-speed", "https://example.com/a.zip"],
            ["download", "--hash", "sha256:bad", "https://example.com/a.zip"],
            ["download", "--header", "NoColonHeader", "https://example.com/a.zip"],
            ["download", "--proxy", "ftp://invalid-proxy", "https://example.com/a.zip"],
            ["download", "--output", "sub/dir.bin", "https://example.com/a.zip"],
            ["download", "--conflict", "invalid-mode", "https://example.com/a.zip"]
        ];

        foreach (string[] args in invalidCases)
        {
            var stderr = new StringWriter();
            int code = await CliApp.RunAsync(args, settings, EnStrings, output: new StringWriter(), error: stderr);
            Assert.AreEqual(AppExitCodes.InvalidInput, code, $"Expected InvalidInput for: {string.Join(' ', args)}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(stderr.ToString()));
        }
    }

    [TestMethod]
    public async Task ResumeSubcommands_ListAndSelectTargets()
    {
        var settings = new ConsoleAppSettings();
        var tasks = new List<IncompleteDownloadInfo>
        {
            new()
            {
                CheckpointFilePath = "C:/dl/a.bin.superdownload.downloading.json",
                TemporaryFilePath = "C:/dl/a.bin.sdtmp",
                DestinationPath = "C:/dl/a.bin",
                FileName = "a.bin",
                Url = "https://example.com/a.bin",
                DownloadedBytes = 50,
                TotalBytes = 100,
                UpdatedAtUtc = DateTime.UtcNow,
                IsIntegrityValid = true
            },
            new()
            {
                CheckpointFilePath = "C:/dl/b.iso.superdownload.downloading.json",
                TemporaryFilePath = "C:/dl/b.iso.sdtmp",
                DestinationPath = "C:/dl/b.iso",
                FileName = "b.iso",
                Url = "https://example.com/b.iso",
                DownloadedBytes = 25,
                TotalBytes = 100,
                UpdatedAtUtc = DateTime.UtcNow,
                IsIntegrityValid = true
            }
        };

        IReadOnlyList<IncompleteDownloadInfo>? resumed = null;
        var deps = new CliRuntimeDependencies
        {
            IncompleteTasksScanner = _ => tasks,
            ResumeExecutor = (selected, _, _) =>
            {
                resumed = selected;
                return Task.FromResult(AppExitCodes.Success);
            }
        };

        var listOut = new StringWriter();
        int listCode = await CliApp.RunAsync(["resume", "list"], settings, EnStrings, deps, listOut, new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, listCode);
        StringAssert.Contains(listOut.ToString(), "[1] a.bin");
        StringAssert.Contains(listOut.ToString(), "[2] b.iso");

        int singleCode = await CliApp.RunAsync(["resume", "2"], settings, EnStrings, deps, new StringWriter(), new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, singleCode);
        Assert.IsNotNull(resumed);
        Assert.AreEqual(1, resumed.Count);
        Assert.AreEqual("b.iso", resumed[0].FileName);

        int allCode = await CliApp.RunAsync(["resume", "--all"], settings, EnStrings, deps, new StringWriter(), new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, allCode);
        Assert.AreEqual(2, resumed.Count);

        int missingCode = await CliApp.RunAsync(["resume", "99"], settings, EnStrings, deps, new StringWriter(), new StringWriter());
        Assert.AreEqual(AppExitCodes.InvalidInput, missingCode);
    }

    [TestMethod]
    public async Task ConfigSubcommands_PathShowValidateAndEdit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sd-cli-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string validPath = Path.Combine(tempDir, "valid.jsonc");
            File.WriteAllText(validPath, "{ // comment\n \"language\": \"en-us\" }");

            var settings = new ConsoleAppSettings();
            bool editorCalled = false;
            var deps = new CliRuntimeDependencies
            {
                ConfigPathProvider = () => validPath,
                ConfigEditorLauncher = (path, _) =>
                {
                    editorCalled = true;
                    Assert.AreEqual(validPath, path);
                    return (true, AppExitCodes.Success, null);
                }
            };

            var pathOut = new StringWriter();
            Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["config", "path"], settings, EnStrings, deps, pathOut, new StringWriter()));
            StringAssert.Contains(pathOut.ToString(), validPath);

            var showOut = new StringWriter();
            Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["config", "show"], settings, EnStrings, deps, showOut, new StringWriter()));
            StringAssert.Contains(showOut.ToString(), "SaveDirectory");

            var valOut = new StringWriter();
            Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["config", "validate"], settings, EnStrings, deps, valOut, new StringWriter()));

            Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["config", "edit"], settings, EnStrings, deps, new StringWriter(), new StringWriter()));
            Assert.IsTrue(editorCalled);

            // Invalid JSONC should fail validate with InvalidInput
            string badPath = Path.Combine(tempDir, "bad.jsonc");
            File.WriteAllText(badPath, "{ invalid json ");
            var badDeps = new CliRuntimeDependencies { ConfigPathProvider = () => badPath };
            int badCode = await CliApp.RunAsync(["config", "validate"], settings, EnStrings, badDeps, new StringWriter(), new StringWriter());
            Assert.AreEqual(AppExitCodes.InvalidInput, badCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ConfigEditor_HeadlessFallback_ReturnsFriendlyErrorWhenNoEditorExists()
    {
        string tempFile = Path.GetTempFileName();
        try
        {
            bool guiCalled = false;
            var result = CliConfigEditor.OpenInEditor(
                tempFile,
                EnStrings,
                envVarGetter: key => key == "SSH_TTY" ? "/dev/ttys001" : null,
                executableResolver: _ => null,
                guiOpener: (_, _) =>
                {
                    guiCalled = true;
                    return (false, "GUI unavailable");
                });

            Assert.IsFalse(result.Success);
            Assert.AreEqual(AppExitCodes.FileSystemOrPermissionError, result.ExitCode);
            if (!OperatingSystem.IsWindows())
            {
                Assert.IsFalse(guiCalled);
                StringAssert.Contains(result.Error, "VISUAL");
            }
            else
            {
                Assert.IsTrue(guiCalled);
            }

            // When a Unix GUI session is present but the OS opener fails, fall back to nano/vi and
            // still return a friendly error when none are available (never spawning a real GUI app).
            if (!OperatingSystem.IsWindows())
            {
                bool desktopGuiCalled = false;
                var desktopFallback = CliConfigEditor.OpenInEditor(
                    tempFile,
                    EnStrings,
                    envVarGetter: key => key == "DISPLAY" ? ":0" : null,
                    executableResolver: _ => null,
                    guiOpener: (_, _) =>
                    {
                        desktopGuiCalled = true;
                        return (false, null);
                    });

                Assert.IsTrue(desktopGuiCalled);
                Assert.IsFalse(desktopFallback.Success);
                Assert.AreEqual(AppExitCodes.FileSystemOrPermissionError, desktopFallback.ExitCode);
                StringAssert.Contains(desktopFallback.Error, "VISUAL");
            }

            IReadOnlyList<string> split = CliConfigEditor.SplitEditorCommand("\"code\" --wait");
            Assert.AreEqual(2, split.Count);
            Assert.AreEqual("code", split[0]);
            Assert.AreEqual("--wait", split[1]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [TestMethod]
    public async Task HistoryUpdateAndAboutSubcommands_WorkWithInjectedDeps()
    {
        var settings = new ConsoleAppSettings();
        bool cleared = false;
        var deps = new CliRuntimeDependencies
        {
            HistoryLoader = () =>
            [
                new DownloadHistoryEntry
                {
                    FileName = "sample.zip",
                    TotalBytes = 4096,
                    IsSuccess = true,
                    TimestampUtc = DateTimeOffset.UtcNow
                }
            ],
            HistoryClearer = () => cleared = true,
            UpdateChecker = (_, channel) => Task.FromResult(new UpdateCheckResult(
                Status: UpdateCheckStatus.UpToDate,
                CurrentVersion: new SemVerVersion(1, 1, 0, null),
                CurrentDisplayVersion: "1.1.0",
                LatestVersion: new SemVerVersion(1, 1, 0, null),
                Release: null,
                MatchedAsset: null,
                Channel: channel,
                FromCache: false,
                IsSkipped: false,
                CheckedAtUtc: DateTimeOffset.UtcNow))
        };

        var histOut = new StringWriter();
        Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["history", "list"], settings, EnStrings, deps, histOut, new StringWriter()));
        StringAssert.Contains(histOut.ToString(), "sample.zip");

        Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["history", "clear"], settings, EnStrings, deps, new StringWriter(), new StringWriter()));
        Assert.IsTrue(cleared);

        var updOut = new StringWriter();
        Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["update", "--channel", "prerelease"], settings, EnStrings, deps, updOut, new StringWriter()));
        StringAssert.Contains(updOut.ToString(), "prerelease");

        int badChan = await CliApp.RunAsync(["update", "--channel", "nightly"], settings, EnStrings, deps, new StringWriter(), new StringWriter());
        Assert.AreEqual(AppExitCodes.InvalidInput, badChan);

        var aboutOut = new StringWriter();
        Assert.AreEqual(AppExitCodes.Success, await CliApp.RunAsync(["about"], settings, ZhStrings, deps, aboutOut, new StringWriter()));
        StringAssert.Contains(aboutOut.ToString(), "SwarmShift");
    }

    [TestMethod]
    public async Task LocalizedHelp_UsesZhCnDescriptionsWhenConfigured()
    {
        var settings = new ConsoleAppSettings { Language = "zh-cn" };
        var stdout = new StringWriter();
        int code = await CliApp.RunAsync(["--help"], settings, ZhStrings, output: stdout, error: new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, code);
        StringAssert.Contains(stdout.ToString(), "SwarmShift™");
        StringAssert.Contains(stdout.ToString(), "恢复");
        StringAssert.Contains(stdout.ToString(), "显示帮助与用法信息");
        StringAssert.Contains(stdout.ToString(), "描述:");
    }

    [TestMethod]
    public async Task CompletionSubcommand_GeneratesScriptsForAllSupportedShells()
    {
        var settings = new ConsoleAppSettings();

        foreach (string shell in new[] { "powershell", "bash", "zsh", "fish" })
        {
            var stdout = new StringWriter();
            int code = await CliApp.RunAsync(
                ["completion", shell, "--command", "sd"],
                settings,
                EnStrings,
                output: stdout,
                error: new StringWriter());

            Assert.AreEqual(AppExitCodes.Success, code, $"Failed for shell: {shell}");
            StringAssert.Contains(stdout.ToString(), "sd");
            StringAssert.Contains(stdout.ToString(), "[suggest:");
        }

        var errOut = new StringWriter();
        int invalidCode = await CliApp.RunAsync(
            ["completion", "cmd"],
            settings,
            EnStrings,
            output: new StringWriter(),
            error: errOut);
        Assert.AreEqual(AppExitCodes.InvalidInput, invalidCode);
        StringAssert.Contains(errOut.ToString(), "cmd");
    }

    [TestMethod]
    public async Task SuggestDirective_ProvidesSubcommandOptionAndDynamicResumeCompletions()
    {
        var settings = new ConsoleAppSettings();
        var tasks = new List<IncompleteDownloadInfo>
        {
            new()
            {
                CheckpointFilePath = "C:/dl/ubuntu.iso.superdownload.downloading.json",
                TemporaryFilePath = "C:/dl/ubuntu.iso.sdtmp",
                DestinationPath = "C:/dl/ubuntu.iso",
                FileName = "ubuntu.iso",
                Url = "https://example.com/ubuntu.iso",
                DownloadedBytes = 10,
                TotalBytes = 100,
                UpdatedAtUtc = DateTime.UtcNow,
                IsIntegrityValid = true
            }
        };
        var deps = new CliRuntimeDependencies
        {
            IncompleteTasksScanner = _ => tasks
        };

        // 1. Subcommand completion at root
        var rootSuggest = new StringWriter();
        int rootCode = await CliApp.RunAsync(["[suggest:0]", ""], settings, EnStrings, deps, rootSuggest, new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, rootCode);
        StringAssert.Contains(rootSuggest.ToString(), "download");
        StringAssert.Contains(rootSuggest.ToString(), "completion");

        // 2. Option value completion for --conflict
        var conflictSuggest = new StringWriter();
        string conflictLine = "download --conflict ";
        int conflictCode = await CliApp.RunAsync(
            [$"[suggest:{conflictLine.Length}]", conflictLine],
            settings,
            EnStrings,
            deps,
            conflictSuggest,
            new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, conflictCode);
        StringAssert.Contains(conflictSuggest.ToString(), "overwrite");
        StringAssert.Contains(conflictSuggest.ToString(), "keep");

        // 3. Dynamic resume task completion
        var resumeSuggest = new StringWriter();
        string resumeLine = "resume ubu";
        int resumeCode = await CliApp.RunAsync(
            [$"[suggest:{resumeLine.Length}]", resumeLine],
            settings,
            EnStrings,
            deps,
            resumeSuggest,
            new StringWriter());
        Assert.AreEqual(AppExitCodes.Success, resumeCode);
        StringAssert.Contains(resumeSuggest.ToString(), "ubuntu.iso");
    }
}
