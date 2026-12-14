using System;
using System.IO;
using System.Linq;

namespace FleetLedger.Infrastructure.Backup;

public class UnsupportedBackupFormatException(string message) : Exception(message);
public class CorruptedBackupException(string message) : Exception(message);

public class FlbContainerReader
{
    public static (FlbHeader Header, byte[] PayloadBytes) ReadContainer(Stream inputStream)
    {
        if (inputStream.Length < FlbHeader.HeaderSize)
        {
            throw new CorruptedBackupException("The backup archive is truncated or corrupted (file size is smaller than the required FLB header).");
        }

        using var reader = new BinaryReader(inputStream, System.Text.Encoding.UTF8, leaveOpen: true);

        // 1. Magic Bytes (4 bytes)
        byte[] magic = reader.ReadBytes(4);
        if (!magic.SequenceEqual(FlbHeader.MagicBytes))
        {
            throw new CorruptedBackupException("The file is not a valid FleetLedger backup archive (FLB1 header signature missing).");
        }

        // 2. Version (2 bytes)
        ushort version = reader.ReadUInt16();
        if (version != FlbHeader.CurrentVersion)
        {
            throw new UnsupportedBackupFormatException(
                $"Unsupported backup container version (v{version}). This installation of FleetLedger supports container version v{FlbHeader.CurrentVersion}.");
        }

        // 3. Algorithm ID (2 bytes)
        ushort algoId = reader.ReadUInt16();
        if (algoId != FlbHeader.AlgoNone && algoId != FlbHeader.AlgoAes256Gcm)
        {
            throw new UnsupportedBackupFormatException($"Unsupported encryption algorithm identifier ({algoId}).");
        }

        // 4. KDF ID (2 bytes)
        ushort kdfId = reader.ReadUInt16();
        if (kdfId != FlbHeader.KdfNone && kdfId != FlbHeader.KdfPbkdf2Sha256)
        {
            throw new UnsupportedBackupFormatException($"Unsupported key derivation function identifier ({kdfId}).");
        }

        // 5. Salt (32 bytes)
        byte[] salt = reader.ReadBytes(FlbHeader.SaltLength);

        // 6. Iteration Count (4 bytes)
        const uint MaxIterationCount = 2_000_000;
        uint iterations = reader.ReadUInt32();
        if (algoId != FlbHeader.AlgoNone && (iterations < 100_000 || iterations > MaxIterationCount))
        {
            throw new CorruptedBackupException($"Invalid iteration count in header ({iterations}). Allowed range is 100,000 to {MaxIterationCount:N0}.");
        }

        // 7. Nonce (12 bytes)
        byte[] nonce = reader.ReadBytes(FlbHeader.NonceLength);

        // 8. Tag (16 bytes)
        byte[] tag = reader.ReadBytes(FlbHeader.TagLength);

        // 9. Original Payload Length (8 bytes)
        ulong originalLength = reader.ReadUInt64();

        // 10. Checksum (32 bytes)
        byte[] checksum = reader.ReadBytes(FlbHeader.ChecksumLength);

        var header = new FlbHeader
        {
            Version = version,
            AlgorithmId = algoId,
            KdfId = kdfId,
            Salt = salt,
            IterationCount = iterations,
            Nonce = nonce,
            Tag = tag,
            OriginalLength = originalLength,
            Checksum = checksum
        };

        // 11. Read remainder payload (bounded against >512 MB / int overflow)
        const long MaxArchivePayloadBytes = 512L * 1024 * 1024;
        long payloadLength = inputStream.Length - inputStream.Position;
        if (payloadLength <= 0)
        {
            throw new CorruptedBackupException("The backup archive contains an empty payload stream.");
        }
        if (payloadLength > MaxArchivePayloadBytes)
        {
            throw new CorruptedBackupException($"The backup archive payload ({payloadLength:N0} bytes) exceeds the maximum supported size ({MaxArchivePayloadBytes:N0} bytes).");
        }

        byte[] payloadBytes = reader.ReadBytes((int)payloadLength);
        return (header, payloadBytes);
    }
}
