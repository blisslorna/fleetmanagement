using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Security;

namespace FleetLedger.Tests;

public class BackupContainerAndSecurityTests
{
    [Fact]
    public void FlbContainer_PackAndUnpack_MatchesOriginalPayloadWithSha256()
    {
        // Arrange
        var manifest = new BackupManifest
        {
            ApplicationVersion = "1.0.0",
            DatabaseName = "test_fleet_db",
            TableCount = 18,
            BackupType = BackupType.FullManual
        };

        string sqlScript = "CREATE TABLE `vehicles` (`id` INT PRIMARY KEY); INSERT INTO `vehicles` VALUES (1);";
        byte[] payloadBytes = BackupIntegrityService.PackPayload(manifest, sqlScript);
        byte[] checksum = BackupIntegrityService.ComputeSha256(payloadBytes);

        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            AlgorithmId = FlbHeader.AlgoNone,
            KdfId = FlbHeader.KdfNone,
            OriginalLength = (ulong)payloadBytes.Length,
            Checksum = checksum
        };

        using var ms = new MemoryStream();
        FlbContainerWriter.WriteContainer(ms, header, payloadBytes);

        // Act
        ms.Position = 0;
        var (readHeader, readPayload) = FlbContainerReader.ReadContainer(ms);

        // Assert
        Assert.Equal(FlbHeader.CurrentVersion, readHeader.Version);
        Assert.Equal(header.OriginalLength, readHeader.OriginalLength);
        Assert.True(BackupIntegrityService.VerifyChecksum(readPayload, header.Checksum));

        var (unpackedManifest, unpackedSql) = BackupIntegrityService.UnpackPayload(readPayload);
        Assert.Equal("test_fleet_db", unpackedManifest.DatabaseName);
        Assert.Equal(18, unpackedManifest.TableCount);
        Assert.Equal(sqlScript, unpackedSql);
    }

    [Fact]
    public void BackupEncryptionService_Uses600kIterations_SupportsOld100kArchives()
    {
        byte[] plainBytes = Encoding.UTF8.GetBytes("Secret Financial Ledger Data 2026");
        string password = "StrongOwnerPassphrase#2026";

        // 1. Current 600,000 baseline
        var (cipher600k, nonce600k, tag600k, salt600k, iters600k) =
            BackupEncryptionService.Encrypt(plainBytes, password, 600000);

        Assert.Equal(600000u, iters600k);
        byte[] decrypted600k = BackupEncryptionService.Decrypt(cipher600k, password, salt600k, nonce600k, tag600k, (int)iters600k);
        Assert.Equal(plainBytes, decrypted600k);

        // 2. Compatibility check with 100,000 legacy archive
        var (cipher100k, nonce100k, tag100k, salt100k, iters100k) =
            BackupEncryptionService.Encrypt(plainBytes, password, 100000);

        Assert.Equal(100000u, iters100k);
        byte[] decrypted100k = BackupEncryptionService.Decrypt(cipher100k, password, salt100k, nonce100k, tag100k, (int)iters100k);
        Assert.Equal(plainBytes, decrypted100k);
    }

    [Fact]
    public void BackupManifest_SerializesAndDeserializesCorrectly()
    {
        var original = new BackupManifest
        {
            ApplicationVersion = "1.0.0",
            BuildNumber = "2026.09.22",
            SchemaVersion = 1,
            CreatedBy = "OwnerUser",
            DatabaseName = "fleetledgerdb",
            BackupType = BackupType.PreRestoreSnapshot,
            TableCount = 18,
            PayloadSha256 = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855"
        };

        string json = original.ToJson();
        var deserialized = BackupManifest.FromJson(json);

        Assert.Equal(original.ApplicationVersion, deserialized.ApplicationVersion);
        Assert.Equal(original.BuildNumber, deserialized.BuildNumber);
        Assert.Equal(original.SchemaVersion, deserialized.SchemaVersion);
        Assert.Equal(original.CreatedBy, deserialized.CreatedBy);
        Assert.Equal(original.DatabaseName, deserialized.DatabaseName);
        Assert.Equal(original.BackupType, deserialized.BackupType);
        Assert.Equal(original.TableCount, deserialized.TableCount);
        Assert.Equal(original.PayloadSha256, deserialized.PayloadSha256);
    }

    [Fact]
    public void BackupPassword_NeverStoredInsideFlbFile()
    {
        string rawPassword = "TopSecretOwnerBackupPassword!@#123";
        byte[] payload = Encoding.UTF8.GetBytes("CREATE TABLE `audit` (`id` INT);");

        var (cipher, nonce, tag, salt, iters) = BackupEncryptionService.Encrypt(payload, rawPassword, 100000);

        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            AlgorithmId = FlbHeader.AlgoAes256Gcm,
            KdfId = FlbHeader.KdfPbkdf2Sha256,
            Salt = salt,
            Nonce = nonce,
            Tag = tag,
            IterationCount = iters,
            OriginalLength = (ulong)payload.Length,
            Checksum = BackupIntegrityService.ComputeSha256(payload)
        };

        using var ms = new MemoryStream();
        FlbContainerWriter.WriteContainer(ms, header, cipher);

        byte[] allBytes = ms.ToArray();
        string asAscii = Encoding.ASCII.GetString(allBytes);
        string asUtf8 = Encoding.UTF8.GetString(allBytes);

        // Assert: The raw password text is NEVER present in the binary file
        Assert.DoesNotContain(rawPassword, asAscii);
        Assert.DoesNotContain(rawPassword, asUtf8);
    }

    [Fact]
    public void DpapiDataProtector_RoundTripsMachineLocalSecrets()
    {
        string secret = "Server=localhost;Port=3306;Database=fleet;Password=Confidential#999;";

        string encrypted = DpapiDataProtector.Protect(secret);
        Assert.False(string.IsNullOrWhiteSpace(encrypted));
        Assert.NotEqual(secret, encrypted);

        string decrypted = DpapiDataProtector.Unprotect(encrypted);
        Assert.Equal(secret, decrypted);
    }
}
