using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class AuthServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task FirstRun_WhenNoOwnerExists_ReturnsTrue()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("FirstRunEmptyDb");
        var hasher = new Pbkdf2PasswordHasher();
        var session = new SessionService();
        var audit = new AuditService(context);
        var authService = new AuthService(context, hasher, session, audit, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

        // Act & Assert
        bool isFirstRun = await authService.IsFirstRunAsync();
        Assert.True(isFirstRun);
    }

    [Fact]
    public async Task InitializeOwner_CreatesOwnerAndEstablishesSession()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("InitOwnerDb");
        var hasher = new Pbkdf2PasswordHasher();
        var session = new SessionService();
        var audit = new AuditService(context);
        var authService = new AuthService(context, hasher, session, audit, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

        var dto = new CreateOwnerDto("fleetboss", "OwnerPass@123", "Main Fleet Owner", "boss@fleetledger.com", "0711000111");

        // Act
        var result = await authService.InitializeOwnerAsync(dto);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal("fleetboss", result.Value.Username);
        Assert.True(session.IsAuthenticated);
        Assert.Equal("fleetboss", session.CurrentOwner?.Username);

        // Subsequent call to IsFirstRun must now be false
        bool isFirstRunAfter = await authService.IsFirstRunAsync();
        Assert.False(isFirstRunAfter);
    }

    [Fact]
    public async Task Login_WithValidCredentials_Succeeds()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("LoginSuccessDb");
        var hasher = new Pbkdf2PasswordHasher();
        var session = new SessionService();
        var audit = new AuditService(context);
        var authService = new AuthService(context, hasher, session, audit, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

        await authService.InitializeOwnerAsync(new CreateOwnerDto("admin", "SecretPassword#2026", "Fleet Manager", null, null));
        session.ClearSession(); // Simulate app restart

        // Act
        var loginResult = await authService.LoginAsync(new LoginDto("admin", "SecretPassword#2026"));

        // Assert
        Assert.True(loginResult.IsSuccess);
        Assert.NotNull(loginResult.Value);
        Assert.Equal("admin", loginResult.Value.Username);
        Assert.True(session.IsAuthenticated);
    }

    [Fact]
    public async Task Login_WithInvalidPassword_Fails()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("LoginFailDb");
        var hasher = new Pbkdf2PasswordHasher();
        var session = new SessionService();
        var audit = new AuditService(context);
        var authService = new AuthService(context, hasher, session, audit, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

        await authService.InitializeOwnerAsync(new CreateOwnerDto("admin", "CorrectPassword123", "Manager", null, null));
        session.ClearSession();

        // Act
        var loginResult = await authService.LoginAsync(new LoginDto("admin", "WrongPassword999"));

        // Assert
        Assert.False(loginResult.IsSuccess);
        Assert.Contains("Invalid username or password", loginResult.ErrorMessage);
        Assert.False(session.IsAuthenticated);
    }
}


