using Xunit;
using FleetLedger.Infrastructure.Security;

namespace FleetLedger.Tests;

public class SecurityTests
{
    private readonly Pbkdf2PasswordHasher _hasher = new();

    [Fact]
    public void HashPassword_GeneratesSaltAndValidHash()
    {
        // Arrange
        string password = "StrongOwnerPassword@2026";

        // Act
        string hash = _hasher.HashPassword(password, out string salt);

        // Assert
        Assert.False(string.IsNullOrWhiteSpace(hash));
        Assert.False(string.IsNullOrWhiteSpace(salt));
        Assert.NotEqual(password, hash);
    }

    [Fact]
    public void VerifyPassword_WithCorrectPassword_ReturnsTrue()
    {
        // Arrange
        string password = "OwnerSecurePass#123";
        string hash = _hasher.HashPassword(password, out string salt);

        // Act
        bool isValid = _hasher.VerifyPassword(password, hash, salt);

        // Assert
        Assert.True(isValid);
    }

    [Fact]
    public void VerifyPassword_WithIncorrectPassword_ReturnsFalse()
    {
        // Arrange
        string password = "CorrectPassword123";
        string wrongPassword = "WrongPassword999";
        string hash = _hasher.HashPassword(password, out string salt);

        // Act
        bool isValid = _hasher.VerifyPassword(wrongPassword, hash, salt);

        // Assert
        Assert.False(isValid);
    }

    [Fact]
    public void HashPassword_SamePasswordDifferentSalts_ProduceDifferentHashes()
    {
        // Arrange
        string password = "CommonFleetPassword";

        // Act
        string hash1 = _hasher.HashPassword(password, out string salt1);
        string hash2 = _hasher.HashPassword(password, out string salt2);

        // Assert
        Assert.NotEqual(salt1, salt2);
        Assert.NotEqual(hash1, hash2);
    }
}
