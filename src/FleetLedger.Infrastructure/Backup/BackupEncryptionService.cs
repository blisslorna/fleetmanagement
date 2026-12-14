using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FleetLedger.Infrastructure.Backup;

public class BackupEncryptionService
{
    public const int DefaultIterationCount = 600000;
    public const int KeySizeBytes = 32; // AES-256

    public static byte[] DeriveKey(string password, byte[] salt, int iterations)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password cannot be empty.", nameof(password));

        using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256);
        return pbkdf2.GetBytes(KeySizeBytes);
    }

    public static byte[] Compress(byte[] rawBytes)
    {
        using var outputStream = new MemoryStream();
        using (var gzipStream = new GZipStream(outputStream, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzipStream.Write(rawBytes, 0, rawBytes.Length);
        }
        return outputStream.ToArray();
    }

    public const int MaxDecompressedBytes = 512 * 1024 * 1024; // 512 MB decompression bomb guardrail

    public static byte[] Decompress(byte[] compressedBytes, int maxDecompressedBytes = MaxDecompressedBytes)
    {
        using var inputStream = new MemoryStream(compressedBytes);
        using var gzipStream = new GZipStream(inputStream, CompressionMode.Decompress);
        using var outputStream = new MemoryStream();
        byte[] buffer = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = gzipStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalRead += read;
            if (totalRead > maxDecompressedBytes)
            {
                throw new InvalidDataException($"Decompressed backup payload exceeded the maximum allowed size ({maxDecompressedBytes:N0} bytes).");
            }
            outputStream.Write(buffer, 0, read);
        }
        return outputStream.ToArray();
    }

    public static (byte[] CipherText, byte[] Nonce, byte[] Tag, byte[] Salt, uint Iterations) Encrypt(
        byte[] plainBytes,
        string password,
        int iterations = DefaultIterationCount)
    {
        byte[] salt = new byte[FlbHeader.SaltLength];
        RandomNumberGenerator.Fill(salt);

        byte[] nonce = new byte[FlbHeader.NonceLength];
        RandomNumberGenerator.Fill(nonce);

        byte[] tag = new byte[FlbHeader.TagLength];
        byte[] key = DeriveKey(password, salt, iterations);

        byte[] cipherText = new byte[plainBytes.Length];

        using var aesGcm = new AesGcm(key, FlbHeader.TagLength);
        aesGcm.Encrypt(nonce, plainBytes, cipherText, tag);

        return (cipherText, nonce, tag, salt, (uint)iterations);
    }

    public static byte[] Decrypt(
        byte[] cipherText,
        string password,
        byte[] salt,
        byte[] nonce,
        byte[] tag,
        int iterations)
    {
        byte[] key = DeriveKey(password, salt, iterations);
        byte[] plainBytes = new byte[cipherText.Length];

        try
        {
            using var aesGcm = new AesGcm(key, FlbHeader.TagLength);
            aesGcm.Decrypt(nonce, cipherText, tag, plainBytes);
            return plainBytes;
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Failed to decrypt backup. The password may be incorrect or the archive has been tampered with.", ex);
        }
    }
}
