using System;
using System.IO;

namespace FleetLedger.Infrastructure.Backup;

public class FlbHeader
{
    public static readonly byte[] MagicBytes = [0x46, 0x4C, 0x42, 0x31]; // "FLB1"
    public const ushort CurrentVersion = 1;
    public const ushort AlgoAes256Gcm = 1;
    public const ushort AlgoNone = 0;
    public const ushort KdfPbkdf2Sha256 = 1;
    public const ushort KdfNone = 0;
    public const int SaltLength = 32;
    public const int NonceLength = 12;
    public const int TagLength = 16;
    public const int ChecksumLength = 32;
    public const int HeaderSize = 114;

    public ushort Version { get; set; } = CurrentVersion;
    public ushort AlgorithmId { get; set; } = AlgoAes256Gcm;
    public ushort KdfId { get; set; } = KdfPbkdf2Sha256;
    public byte[] Salt { get; set; } = new byte[SaltLength];
    public uint IterationCount { get; set; } = 600000;
    public byte[] Nonce { get; set; } = new byte[NonceLength];
    public byte[] Tag { get; set; } = new byte[TagLength];
    public ulong OriginalLength { get; set; }
    public byte[] Checksum { get; set; } = new byte[ChecksumLength];
}

public class FlbContainerWriter
{
    public static void WriteContainer(Stream outputStream, FlbHeader header, byte[] payloadBytes)
    {
        using var writer = new BinaryWriter(outputStream, System.Text.Encoding.UTF8, leaveOpen: true);

        // 1. Magic Bytes (4 bytes)
        writer.Write(FlbHeader.MagicBytes);

        // 2. Version (2 bytes)
        writer.Write(header.Version);

        // 3. Algorithm ID (2 bytes)
        writer.Write(header.AlgorithmId);

        // 4. KDF ID (2 bytes)
        writer.Write(header.KdfId);

        // 5. Salt (32 bytes)
        byte[] salt = header.Salt.Length == FlbHeader.SaltLength ? header.Salt : new byte[FlbHeader.SaltLength];
        writer.Write(salt);

        // 6. Iteration Count (4 bytes)
        writer.Write(header.IterationCount);

        // 7. Nonce (12 bytes)
        byte[] nonce = header.Nonce.Length == FlbHeader.NonceLength ? header.Nonce : new byte[FlbHeader.NonceLength];
        writer.Write(nonce);

        // 8. Tag (16 bytes)
        byte[] tag = header.Tag.Length == FlbHeader.TagLength ? header.Tag : new byte[FlbHeader.TagLength];
        writer.Write(tag);

        // 9. Original Payload Length (8 bytes)
        writer.Write(header.OriginalLength);

        // 10. SHA-256 Checksum (32 bytes)
        byte[] checksum = header.Checksum.Length == FlbHeader.ChecksumLength ? header.Checksum : new byte[FlbHeader.ChecksumLength];
        writer.Write(checksum);

        // 11. Payload
        writer.Write(payloadBytes);
        writer.Flush();
    }
}
