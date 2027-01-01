using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class AppExitCodesTests
{
    [TestMethod]
    public void FromException_MapsExceptionsToExpectedNonZeroExitCodes()
    {
        Assert.AreEqual(AppExitCodes.GeneralFailure, AppExitCodes.FromException(null));
        Assert.AreEqual(AppExitCodes.GeneralFailure, AppExitCodes.FromException(new InvalidOperationException("boom")));
        Assert.AreEqual(AppExitCodes.Cancelled, AppExitCodes.FromException(new OperationCanceledException()));
        Assert.AreEqual(AppExitCodes.InvalidInput, AppExitCodes.FromException(new UriFormatException("bad url")));
        Assert.AreEqual(AppExitCodes.FileSystemOrPermissionError, AppExitCodes.FromException(new InsufficientDiskSpaceException("full", 100, 10)));
        Assert.AreEqual(AppExitCodes.FileSystemOrPermissionError, AppExitCodes.FromException(new PermissionDeniedException("denied")));
        Assert.AreEqual(AppExitCodes.FileSystemOrPermissionError, AppExitCodes.FromException(new UnauthorizedAccessException("denied")));
        Assert.AreEqual(
            AppExitCodes.IntegrityMismatch,
            AppExitCodes.FromException(new DownloadException(DownloadErrorCategory.CheckpointTampered, "hash mismatch")));
        Assert.AreEqual(
            AppExitCodes.GeneralFailure,
            AppExitCodes.FromException(new DownloadException(DownloadErrorCategory.FatalClientError, "404", HttpStatusCode.NotFound, isRetryable: false)));
        Assert.AreEqual(
            AppExitCodes.FileSystemOrPermissionError,
            AppExitCodes.FromException(new AggregateException(new PermissionDeniedException("wrapped"))));
    }

    [TestMethod]
    public async Task RunCliArgsAsync_InvalidInput_ReturnsNonZeroExitCode()
    {
        var settings = new ConsoleAppSettings();
        ConsoleStrings strings = ConsoleStrings.FromLanguage("en-us");

        int code = await Program.RunCliArgsAsync(["not-a-valid-url"], settings, strings);
        Assert.AreEqual(AppExitCodes.InvalidInput, code);
        Assert.AreNotEqual(0, code);

        int emptyCode = await Program.RunCliArgsAsync([], settings, strings);
        Assert.AreEqual(AppExitCodes.InvalidInput, emptyCode);
    }

    [TestMethod]
    public async Task RunCliArgsAsync_PropagatesFailureAndSuccessExitCodesFromDownloadFlow()
    {
        var settings = new ConsoleAppSettings();
        ConsoleStrings strings = ConsoleStrings.FromLanguage("en-us");

        int failCode = await Program.RunCliArgsAsync(
            ["https://example.com/missing.bin"],
            settings,
            strings,
            downloadRunner: (_, _, _) => Task.FromResult(AppExitCodes.GeneralFailure));
        Assert.AreEqual(AppExitCodes.GeneralFailure, failCode);

        int okCode = await Program.RunCliArgsAsync(
            ["curl", "https://example.com/archive.tar.gz"],
            settings,
            strings,
            downloadRunner: (url, _, _) =>
            {
                Assert.AreEqual("https://example.com/archive.tar.gz", url);
                return Task.FromResult(AppExitCodes.Success);
            });
        Assert.AreEqual(AppExitCodes.Success, okCode);
    }

    [TestMethod]
    public async Task RunCliArgsAsync_UnreachableLocalPort_ReturnsNonZeroExitCodeEndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sd-cli-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int closedPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var settings = new ConsoleAppSettings
            {
                SaveDirectory = tempDir,
                SaveDownloadLog = "never",
                Download = new DownloadSettings
                {
                    ProxyMode = "direct",
                    MaxConsecutiveRetries = 0,
                    HeaderTimeoutSeconds = 2,
                    EnableServerGeoLookup = false,
                    AutoProbeCompanionHash = false
                }
            };
            ConsoleStrings strings = ConsoleStrings.FromLanguage("en-us");

            // Closed ephemeral loopback port refuses connections immediately across Windows/Linux/macOS.
            int exitCode = await Program.RunCliArgsAsync(
                [$"http://127.0.0.1:{closedPort}/nonexistent.bin"],
                settings,
                strings);

            Assert.AreNotEqual(0, exitCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
