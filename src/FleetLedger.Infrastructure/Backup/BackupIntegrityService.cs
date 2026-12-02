using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FleetLedger.Infrastructure.Backup;

public class BackupIntegrityService
{
    public static byte[] ComputeSha256(byte[] data)
    {
        return SHA256.HashData(data);
    }

    public static string ComputeSha256Hex(byte[] data)
    {
        return Convert.ToHexString(ComputeSha256(data));
    }

    public static bool VerifyChecksum(byte[] data, byte[] expectedChecksum)
    {
        byte[] actual = ComputeSha256(data);
        return CryptographicOperations.FixedTimeEquals(actual, expectedChecksum);
    }

    public static byte[] PackPayload(BackupManifest manifest, string sqlScript)
    {
        byte[] manifestBytes = Encoding.UTF8.GetBytes(manifest.ToJson());
        byte[] sqlBytes = Encoding.UTF8.GetBytes(sqlScript);

        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        writer.Write(manifestBytes.Length);
        writer.Write(manifestBytes);
        writer.Write(sqlBytes);
        writer.Flush();

        return ms.ToArray();
    }

    public static (BackupManifest Manifest, string SqlScript) UnpackPayload(byte[] payloadBytes)
    {
        if (payloadBytes.Length < 4)
        {
            throw new CorruptedBackupException("The unpacked backup payload is truncated.");
        }

        using var ms = new MemoryStream(payloadBytes);
        using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        int manifestLength = reader.ReadInt32();
        if (manifestLength <= 0 || manifestLength > payloadBytes.Length - 4)
        {
            throw new CorruptedBackupException("The backup manifest length is invalid or out of bounds.");
        }

        byte[] manifestBytes = reader.ReadBytes(manifestLength);
        string manifestJson = Encoding.UTF8.GetString(manifestBytes);
        var manifest = BackupManifest.FromJson(manifestJson);

        int sqlLength = (int)(ms.Length - ms.Position);
        if (sqlLength <= 0)
        {
            throw new CorruptedBackupException("The backup archive contains no SQL database script.");
        }

        byte[] sqlBytes = reader.ReadBytes(sqlLength);
        string sqlScript = Encoding.UTF8.GetString(sqlBytes);

        if (!sqlScript.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase) &&
            !sqlScript.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase))
        {
            throw new CorruptedBackupException("The backup payload does not contain valid SQL schema or data statements.");
        }

        return (manifest, sqlScript);
    }
}
