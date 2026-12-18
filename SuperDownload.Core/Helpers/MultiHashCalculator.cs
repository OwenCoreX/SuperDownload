using System.Buffers;
using System.IO.Hashing;
using System.Security.Cryptography;

namespace SuperDownload.Core.Helpers;

public sealed record HashResult(string Algorithm, string? Hex, bool Supported, string? Error = null);

public static class MultiHashCalculator
{
    private const int BufferSize = 1024 * 1024; // 1 MiB

    public static async Task<IReadOnlyList<HashResult>> ComputeAsync(
        string filePath,
        IReadOnlyList<string> algorithms,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(algorithms);

        if (algorithms.Count == 0)
        {
            return [];
        }

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("File to hash was not found.", filePath);
        }

        var slots = new HashSlot[algorithms.Count];
        var activeSlots = new List<HashSlot>(algorithms.Count);

        try
        {
            for (int i = 0; i < algorithms.Count; i++)
            {
                string originalName = algorithms[i];
                slots[i] = CreateSlot(originalName);
                if (slots[i].IsActive)
                {
                    activeSlots.Add(slots[i]);
                }
            }

            if (activeSlots.Count > 0)
            {
                var fileStreamOptions = new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.Read,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                    BufferSize = BufferSize
                };

                byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    await using var stream = new FileStream(filePath, fileStreamOptions);
                    long totalLength = stream.Length;
                    long totalRead = 0;

                    progress?.Report(0.0);

                    int bytesRead;
                    while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        ReadOnlySpan<byte> slice = buffer.AsSpan(0, bytesRead);
                        for (int i = 0; i < activeSlots.Count; i++)
                        {
                            activeSlots[i].Append(slice);
                        }

                        totalRead += bytesRead;
                        if (totalLength > 0 && progress != null)
                        {
                            progress.Report(Math.Clamp((double)totalRead / totalLength, 0.0, 1.0));
                        }
                    }

                    progress?.Report(1.0);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            var results = new HashResult[slots.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                results[i] = slots[i].FinalizeResult();
            }

            return results;
        }
        finally
        {
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i]?.Dispose();
            }
        }
    }

    private static string NormalizeAlgorithmName(string? algorithm)
    {
        if (string.IsNullOrWhiteSpace(algorithm))
        {
            return string.Empty;
        }

        Span<char> buffer = stackalloc char[algorithm.Length];
        int length = 0;
        foreach (char c in algorithm)
        {
            if (c is '-' or '_' || char.IsWhiteSpace(c))
            {
                continue;
            }

            buffer[length++] = char.ToUpperInvariant(c);
        }

        return new string(buffer[..length]);
    }

    private static HashSlot CreateSlot(string originalName)
    {
        string normalized = NormalizeAlgorithmName(originalName);

        try
        {
            return normalized switch
            {
                "MD5" => HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.MD5)),
                "SHA1" => HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA1)),
                "SHA256" => HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA256)),
                "SHA384" => HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA384)),
                "SHA512" => HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA512)),
                "SHA3256" => SHA3_256.IsSupported
                    ? HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA3_256))
                    : HashSlot.Unsupported(originalName, "Not supported on this platform"),
                "SHA3384" => SHA3_384.IsSupported
                    ? HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA3_384))
                    : HashSlot.Unsupported(originalName, "Not supported on this platform"),
                "SHA3512" => SHA3_512.IsSupported
                    ? HashSlot.FromCrypto(originalName, IncrementalHash.CreateHash(HashAlgorithmName.SHA3_512))
                    : HashSlot.Unsupported(originalName, "Not supported on this platform"),
                "CRC32" => HashSlot.FromNonCrypto(originalName, new Crc32()),
                "XXHASH64" => HashSlot.FromNonCrypto(originalName, new XxHash64()),
                _ => HashSlot.Unsupported(originalName, "Not supported on this platform")
            };
        }
        catch (PlatformNotSupportedException)
        {
            return HashSlot.Unsupported(originalName, "Not supported on this platform");
        }
        catch (CryptographicException ex)
        {
            return HashSlot.Unsupported(originalName, ex.Message);
        }
    }

    private sealed class HashSlot : IDisposable
    {
        private readonly string _algorithm;
        private readonly IncrementalHash? _cryptoHasher;
        private readonly NonCryptographicHashAlgorithm? _nonCryptoHasher;
        private readonly string? _error;

        private HashSlot(
            string algorithm,
            IncrementalHash? cryptoHasher,
            NonCryptographicHashAlgorithm? nonCryptoHasher,
            string? error)
        {
            _algorithm = algorithm;
            _cryptoHasher = cryptoHasher;
            _nonCryptoHasher = nonCryptoHasher;
            _error = error;
        }

        public bool IsActive => _cryptoHasher != null || _nonCryptoHasher != null;

        public static HashSlot FromCrypto(string algorithm, IncrementalHash hasher) =>
            new(algorithm, hasher, null, null);

        public static HashSlot FromNonCrypto(string algorithm, NonCryptographicHashAlgorithm hasher) =>
            new(algorithm, null, hasher, null);

        public static HashSlot Unsupported(string algorithm, string error) =>
            new(algorithm, null, null, error);

        public void Append(ReadOnlySpan<byte> data)
        {
            _cryptoHasher?.AppendData(data);
            _nonCryptoHasher?.Append(data);
        }

        public HashResult FinalizeResult()
        {
            if (_cryptoHasher != null)
            {
                byte[] hash = _cryptoHasher.GetHashAndReset();
                return new HashResult(_algorithm, Convert.ToHexStringLower(hash), true);
            }

            if (_nonCryptoHasher != null)
            {
                byte[] hash = _nonCryptoHasher.GetHashAndReset();
                return new HashResult(_algorithm, Convert.ToHexStringLower(hash), true);
            }

            return new HashResult(_algorithm, null, false, _error ?? "Not supported on this platform");
        }

        public void Dispose()
        {
            _cryptoHasher?.Dispose();
        }
    }
}
