using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;

namespace SuperDownload.Tests;

[TestClass]
public sealed class DownloadCheckpointManagerTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SuperDownload_CheckpointTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup errors.
        }
    }

    private DownloadTask CreateSampleTask(string fileName = "installer.iso", long totalBytes = 4096)
    {
        string destPath = Path.Combine(_tempDir, fileName);
        var chunk0 = new Chunk(0, 0, 2047) { DownloadedBytes = 2048, State = ChunkState.Completed, ETag = "\"etag-1\"" };
        var chunk1 = new Chunk(1, 2048, totalBytes - 1) { DownloadedBytes = 512, State = ChunkState.Downloading, ETag = "\"etag-1\"" };

        var task = new DownloadTask
        {
            Id = "task-001",
            Url = "https://cdn.example.com/installer.iso",
            DestinationPath = destPath,
            FileName = fileName,
            MimeType = "application/octet-stream",
            Etag = "\"etag-1\"",
            LastModified = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            ContentLength = totalBytes,
            SupportsRange = true,
            InitialChunkSize = 2048,
            LastChunkSize = 2048,
            UsedMultiThread = true,
            Chunks = [chunk0, chunk1],
            ExpectedHash = new ExpectedHashInfo("SHA256", new string('a', 64), "URL")
        };

        // Create matching companion temporary data file of full pre-allocated size
        using (var fs = File.Create(task.TemporaryFilePath))
        {
            fs.SetLength(totalBytes);
        }

        return task;
    }

    #region Item 19: Save, Scan, LoadAndVerify, UpdateExpectedHash & Delete Round-Trip

    [TestMethod]
    public void SaveScanAndLoad_ValidTask_RoundTripsProgressChunksAndExpectedHash()
    {
        DownloadTask original = CreateSampleTask();
        DownloadCheckpointManager.Save(original, accumulatedElapsedMilliseconds: 12_345);

        Assert.IsTrue(File.Exists(original.CheckpointFilePath));

        IReadOnlyList<IncompleteDownloadInfo> scanned = DownloadCheckpointManager.ScanIncompleteTasks(_tempDir);
        Assert.AreEqual(1, scanned.Count);
        IncompleteDownloadInfo info = scanned[0];
        Assert.IsTrue(info.IsIntegrityValid, info.ValidationError);
        Assert.IsNull(info.ValidationError);
        Assert.AreEqual("installer.iso", info.FileName);
        Assert.AreEqual(2560L, info.DownloadedBytes);
        Assert.AreEqual(4096L, info.TotalBytes);
        Assert.AreEqual(2, info.ChunkCount);
        Assert.AreEqual("SHA256", info.ExpectedHash?.Algorithm);

        DownloadTask restored = DownloadCheckpointManager.LoadAndVerifyTask(original.CheckpointFilePath);
        Assert.AreEqual(original.Id, restored.Id);
        Assert.AreEqual(original.Url, restored.Url);
        Assert.AreEqual(12_345L, restored.AccumulatedElapsedMilliseconds);
        Assert.IsTrue(restored.IsResumedTask);
        Assert.AreEqual(DownloadState.Paused, restored.State);
        Assert.AreEqual(original.ExpectedHash, restored.ExpectedHash);

        List<Chunk> restoredChunks = restored.GetChunksSnapshot();
        Assert.AreEqual(2, restoredChunks.Count);
        Assert.AreEqual(ChunkState.Completed, restoredChunks[0].State);
        Assert.AreEqual(2048L, restoredChunks[0].DownloadedBytes);
        // Incomplete chunk must be reset from Downloading -> Pending while preserving DownloadedBytes
        Assert.AreEqual(ChunkState.Pending, restoredChunks[1].State);
        Assert.AreEqual(512L, restoredChunks[1].DownloadedBytes);
    }

    [TestMethod]
    public void UpdateExpectedHash_ResignsCheckpointAndRemainsVerifiable()
    {
        DownloadTask task = CreateSampleTask();
        DownloadCheckpointManager.Save(task);

        var updatedHash = new ExpectedHashInfo("MD5", new string('b', 32), "User");
        DownloadCheckpointManager.UpdateExpectedHash(task.CheckpointFilePath, updatedHash);

        DownloadTask restored = DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath);
        Assert.AreEqual("MD5", restored.ExpectedHash?.Algorithm);
        Assert.AreEqual(new string('b', 32), restored.ExpectedHash?.HexValue);
        Assert.AreEqual("User", restored.ExpectedHash?.Source);
    }

    [TestMethod]
    public void DeleteCheckpointFiles_RespectsDeleteTemporaryDataFileFlag()
    {
        DownloadTask task1 = CreateSampleTask("keep-data.bin");
        DownloadCheckpointManager.Save(task1);
        File.WriteAllText($"{task1.CheckpointFilePath}.tmp", "leftover");

        DownloadCheckpointManager.DeleteCheckpointFiles(task1, deleteTemporaryDataFile: false);
        Assert.IsFalse(File.Exists(task1.CheckpointFilePath));
        Assert.IsFalse(File.Exists($"{task1.CheckpointFilePath}.tmp"));
        Assert.IsTrue(File.Exists(task1.TemporaryFilePath));

        DownloadTask task2 = CreateSampleTask("remove-all.bin");
        DownloadCheckpointManager.Save(task2);
        DownloadCheckpointManager.DeleteCheckpointFiles(task2, deleteTemporaryDataFile: true);
        Assert.IsFalse(File.Exists(task2.CheckpointFilePath));
        Assert.IsFalse(File.Exists(task2.TemporaryFilePath));
    }

    #endregion

    #region Item 20: Anti-Tamper HMAC Verification & Cross-File Swap Prevention

    [TestMethod]
    public void LoadAndVerifyTask_TamperedFieldOrSignature_ThrowsCheckpointTamperedException()
    {
        DownloadTask task = CreateSampleTask();
        DownloadCheckpointManager.Save(task);

        string json = File.ReadAllText(task.CheckpointFilePath);
        DownloadCheckpointRecord record = JsonSerializer.Deserialize<DownloadCheckpointRecord>(json)!;

        // 1. Tamper URL without re-signing
        record.Url = "https://evil.example.com/malware.exe";
        File.WriteAllText(task.CheckpointFilePath, JsonSerializer.Serialize(record));
        Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath));

        // 2. Restore original, flip a single hex character in signature
        DownloadCheckpointManager.Save(task);
        json = File.ReadAllText(task.CheckpointFilePath);
        record = JsonSerializer.Deserialize<DownloadCheckpointRecord>(json)!;
        char flipped = record.IntegritySignature[0] == 'a' ? 'b' : 'a';
        record.IntegritySignature = flipped + record.IntegritySignature[1..];
        File.WriteAllText(task.CheckpointFilePath, JsonSerializer.Serialize(record));

        Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath));

        IReadOnlyList<IncompleteDownloadInfo> scanned = DownloadCheckpointManager.ScanIncompleteTasks(_tempDir);
        Assert.AreEqual(1, scanned.Count);
        Assert.IsFalse(scanned[0].IsIntegrityValid);
    }

    [TestMethod]
    public void LoadAndVerifyTask_SwappedCheckpointFilename_ThrowsCheckpointTamperedException()
    {
        DownloadTask task = CreateSampleTask("original.bin");
        DownloadCheckpointManager.Save(task);

        string swappedPath = Path.Combine(_tempDir, $"other.bin{DownloadCheckpointManager.CheckpointExtension}");
        File.Move(task.CheckpointFilePath, swappedPath);

        var ex = Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(swappedPath));
        StringAssert.Contains(ex.Message, "filename mismatch");
    }

    [TestMethod]
    public void LoadAndVerifyTask_CorruptedJsonOrUnsupportedVersion_ThrowsCheckpointTamperedException()
    {
        string badJsonPath = Path.Combine(_tempDir, $"corrupt.bin{DownloadCheckpointManager.CheckpointExtension}");
        File.WriteAllText(badJsonPath, "{ not valid json");

        Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(badJsonPath));

        IReadOnlyList<IncompleteDownloadInfo> scanned = DownloadCheckpointManager.ScanIncompleteTasks(_tempDir);
        Assert.AreEqual(1, scanned.Count);
        Assert.IsFalse(scanned[0].IsIntegrityValid);

        DownloadTask task = CreateSampleTask("badver.bin");
        DownloadCheckpointManager.Save(task);
        var record = JsonSerializer.Deserialize<DownloadCheckpointRecord>(File.ReadAllText(task.CheckpointFilePath))!;
        record.FormatVersion = 99;
        File.WriteAllText(task.CheckpointFilePath, JsonSerializer.Serialize(record));

        Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath));
    }

    #endregion

    #region Item 21: Companion Data File Consistency (Missing / Truncated / Oversized)

    [TestMethod]
    public void LoadAndVerifyTask_MissingCompanionDataFile_ThrowsCheckpointTamperedException()
    {
        DownloadTask task = CreateSampleTask("missing-data.bin");
        DownloadCheckpointManager.Save(task);
        File.Delete(task.TemporaryFilePath);

        var ex = Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath));
        StringAssert.Contains(ex.Message, "Companion data file is missing");
    }

    [TestMethod]
    public void LoadAndVerifyTask_TruncatedCompanionDataFile_BoundaryCheck()
    {
        DownloadTask task = CreateSampleTask("truncated.bin", totalBytes: 4096);
        // Max recorded written offset is chunk1.StartByte (2048) + chunk1.DownloadedBytes (512) = 2560
        DownloadCheckpointManager.Save(task);

        // Exactly 2560 bytes -> valid
        using (var fs = File.OpenWrite(task.TemporaryFilePath))
        {
            fs.SetLength(2560);
        }

        DownloadTask ok = DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath);
        Assert.AreEqual(2560L, ok.DownloadBytes);

        // 2559 bytes (1 byte truncated) -> MUST fail
        using (var fs = File.OpenWrite(task.TemporaryFilePath))
        {
            fs.SetLength(2559);
        }

        var ex = Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath));
        StringAssert.Contains(ex.Message, "truncated");
    }

    [TestMethod]
    public void LoadAndVerifyTask_OversizedCompanionDataFile_ThrowsCheckpointTamperedException()
    {
        DownloadTask task = CreateSampleTask("oversized.bin", totalBytes: 4096);
        DownloadCheckpointManager.Save(task);

        using (var fs = File.OpenWrite(task.TemporaryFilePath))
        {
            fs.SetLength(4097);
        }

        var ex = Assert.ThrowsException<CheckpointTamperedException>(() =>
            DownloadCheckpointManager.LoadAndVerifyTask(task.CheckpointFilePath));
        StringAssert.Contains(ex.Message, "exceeds expected ContentLength");
    }

    #endregion
}
