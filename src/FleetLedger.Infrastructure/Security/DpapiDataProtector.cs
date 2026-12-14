using System;
using System.Security.Cryptography;
using System.Text;

namespace FleetLedger.Infrastructure.Security;

public static class DpapiDataProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FleetLedger.LocalDataProtection.Entropy.2026");
    private const string AesPrefix = "ENC_AES:";
    private const string NonWinLegacyPrefix = "NON_WIN:";

    private static byte[] GetFallbackKey()
    {
        string? envKey = Environment.GetEnvironmentVariable("FLEETLEDGER_DATA_KEY");
        if (string.IsNullOrWhiteSpace(envKey))
        {
            throw new CryptographicException(
                "FLEETLEDGER_DATA_KEY environment variable must be configured when Windows DPAPI is unavailable or cross-machine encryption is requested.");
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(envKey));
    }

    public static string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;

        // Use Windows DPAPI if running on Windows and no explicit cross-platform key is forced
        if (OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLEETLEDGER_DATA_KEY")))
        {
            try
            {
                byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
                byte[] cipherBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(cipherBytes);
            }
            catch
            {
                // Fall through to cross-platform AES-GCM
            }
        }

        // Cross-platform AES-256-GCM
        try
        {
            byte[] key = GetFallbackKey();
            byte[] nonce = new byte[12];
            RandomNumberGenerator.Fill(nonce);
            byte[] tag = new byte[16];
            byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
            byte[] cipherBytes = new byte[plainBytes.Length];

            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

            // Pack nonce (12) + tag (16) + cipherBytes
            byte[] payload = new byte[nonce.Length + tag.Length + cipherBytes.Length];
            Buffer.BlockCopy(nonce, 0, payload, 0, nonce.Length);
            Buffer.BlockCopy(tag, 0, payload, nonce.Length, tag.Length);
            Buffer.BlockCopy(cipherBytes, 0, payload, nonce.Length + tag.Length, cipherBytes.Length);

            return AesPrefix + Convert.ToBase64String(payload);
        }
        catch (Exception ex)
        {
            throw new CryptographicException("Failed to protect secret using cross-platform encryption.", ex);
        }
    }

    public static string Unprotect(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return string.Empty;

        // 1. Cross-platform AES-256-GCM format
        if (cipherText.StartsWith(AesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                byte[] payload = Convert.FromBase64String(cipherText[AesPrefix.Length..]);
                if (payload.Length < 28) throw new CryptographicException("Invalid ciphertext length.");

                byte[] nonce = new byte[12];
                byte[] tag = new byte[16];
                int cipherLength = payload.Length - 28;
                byte[] cipherBytes = new byte[cipherLength];

                Buffer.BlockCopy(payload, 0, nonce, 0, 12);
                Buffer.BlockCopy(payload, 12, tag, 0, 16);
                Buffer.BlockCopy(payload, 28, cipherBytes, 0, cipherLength);

                byte[] key = GetFallbackKey();
                byte[] plainBytes = new byte[cipherLength];

                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipherBytes, tag, plainBytes);

                return Encoding.UTF8.GetString(plainBytes);
            }
            catch (Exception ex)
            {
                throw new CryptographicException("Failed to decrypt secret with AES-GCM.", ex);
            }
        }

        // 2. Legacy non-windows test marker
        if (cipherText.StartsWith(NonWinLegacyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            byte[] plainBytes = Convert.FromBase64String(cipherText[NonWinLegacyPrefix.Length..]);
            return Encoding.UTF8.GetString(plainBytes);
        }

        // 3. Windows DPAPI
        if (OperatingSystem.IsWindows())
        {
            try
            {
                byte[] cipherBytes = Convert.FromBase64String(cipherText);
                byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch (Exception ex)
            {
                throw new CryptographicException("Failed to unprotect secret via Windows DPAPI.", ex);
            }
        }

        throw new PlatformNotSupportedException("This secret was protected using Windows DPAPI and cannot be decrypted on a non-Windows host without re-encryption.");
    }
}
