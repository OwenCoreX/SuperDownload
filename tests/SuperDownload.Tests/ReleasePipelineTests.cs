using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SuperDownload.Tests;

[TestClass]
public sealed class ReleasePipelineTests
{
    [TestMethod]
    public void UnixTarArchive_PreservesExecutablePermissionBitsInTarHeader()
    {
        using var ms = new MemoryStream();
        UnixFileMode expectedMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        using (var gzipOut = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzipOut, TarEntryFormat.Pax, leaveOpen: false))
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "./SuperDownload.ConsoleApp")
            {
                Mode = expectedMode,
                DataStream = new MemoryStream([0x7F, (byte)'E', (byte)'L', (byte)'F'])
            };
            writer.WriteEntry(entry);
        }

        ms.Position = 0;
        using var gzipIn = new GZipStream(ms, CompressionMode.Decompress);
        using var reader = new TarReader(gzipIn);
        TarEntry? readEntry = reader.GetNextEntry();

        Assert.IsNotNull(readEntry);
        Assert.AreEqual("./SuperDownload.ConsoleApp", readEntry.Name);
        Assert.AreNotEqual(UnixFileMode.None, readEntry.Mode & UnixFileMode.UserExecute);
        Assert.AreEqual(expectedMode, readEntry.Mode);
    }

    [TestMethod]
    public void Workflows_EnforceAndVerifyUnixTarExecutablePermissions()
    {
        string repoRoot = LocateRepoRoot();
        string releaseYaml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "release.yaml"));
        string ciYaml = File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "ci.yaml"));

        StringAssert.Contains(releaseYaml, "chmod +x ./publish/${{ matrix.rid }}/SuperDownload.ConsoleApp");
        StringAssert.Contains(releaseYaml, "tar -tvzf");
        StringAssert.Contains(releaseYaml, "test -x");
        StringAssert.Contains(releaseYaml, "Verify Unix Tar Executable Permissions");

        StringAssert.Contains(ciYaml, "linux-x64");
        StringAssert.Contains(ciYaml, "chmod +x");
        StringAssert.Contains(ciYaml, "tar -tvzf");
        StringAssert.Contains(ciYaml, "test -x");
    }

    private static string LocateRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SuperDownload.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate SuperDownload.slnx from test base directory.");
    }
}
