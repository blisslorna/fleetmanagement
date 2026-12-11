using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Domain.Entities;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class AccountControllerTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new FleetLedgerDbContext(opts);
    }

    private static AccountController CreateController(FleetLedgerDbContext db, string username, string role = "Owner")
    {
        var hasher = new Pbkdf2PasswordHasher();
        var audit = new AuditService(db);
        var ctrl = new AccountController(db, hasher, audit)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, username),
                        new Claim(ClaimTypes.Name, username),
                        new Claim(ClaimTypes.Role, role)
                    }, "TestAuth"))
                }
            }
        };
        return ctrl;
    }

    [Fact]
    public async Task SelfProfile_GetAndUpdate_EnforcesEmailUniqueness_AndWritesAuditLog()
    {
        using var db = CreateDb(nameof(SelfProfile_GetAndUpdate_EnforcesEmailUniqueness_AndWritesAuditLog));
        var hasher = new Pbkdf2PasswordHasher();
        var h1 = hasher.HashPassword("StartPass1", out var s1);
        var h2 = hasher.HashPassword("OtherPass1", out var s2);

        db.Owners.AddRange(
            new Owner { Username = "lorna", FullName = "Lorna Njoki", Email = "lorna@fleet.co.ke", PhoneNumber = "0711000111", Role = "Owner", PasswordHash = h1, PasswordSalt = s1, LastLoginAt = DateTime.UtcNow },
            new Owner { Username = "peter", FullName = "Peter Mwangi", Email = "peter@fleet.co.ke", PhoneNumber = "0722000222", Role = "FinanceOfficer", PasswordHash = h2, PasswordSalt = s2 }
        );
        await db.SaveChangesAsync();

        var ctrl = CreateController(db, "lorna");

        // GET /api/account/me
        var meRes = Assert.IsType<OkObjectResult>(await ctrl.GetMe());
        Assert.Equal("LN", AccountController.ComputeInitials("Lorna Njoki", "lorna"));
        Assert.NotNull(meRes.Value);

        // Duplicate email rejected with 409 Conflict
        var dupRes = await ctrl.UpdateProfile(new AccountController.UpdateSelfProfileRequest("Lorna Njoki", "peter@fleet.co.ke", "0711999888"));
        Assert.IsType<ConflictObjectResult>(dupRes);

        // Valid self-profile update succeeds and logs SelfProfileUpdated
        var okRes = await ctrl.UpdateProfile(new AccountController.UpdateSelfProfileRequest("Lorna Wanjiku", "lorna.new@fleet.co.ke", "0711999888"));
        Assert.IsType<OkObjectResult>(okRes);

        var updated = await db.Owners.SingleAsync(o => o.Username == "lorna");
        Assert.Equal("Lorna Wanjiku", updated.FullName);
        Assert.Equal("lorna.new@fleet.co.ke", updated.Email);
        Assert.Equal("0711999888", updated.PhoneNumber);

        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "SelfProfileUpdated");
        Assert.Equal("lorna", audit.PerformedBy);
        Assert.Contains("Lorna Wanjiku", audit.NewValue);
    }

    [Fact]
    public async Task ChangePassword_VerifiesCurrentAndPolicy_UpdatesHash_AndNeverLogsPlaintext()
    {
        using var db = CreateDb(nameof(ChangePassword_VerifiesCurrentAndPolicy_UpdatesHash_AndNeverLogsPlaintext));
        var hasher = new Pbkdf2PasswordHasher();
        var hash = hasher.HashPassword("CurrentPass1", out var salt);

        db.Owners.Add(new Owner { Username = "owner1", FullName = "Fleet Owner", Role = "Owner", PasswordHash = hash, PasswordSalt = salt });
        await db.SaveChangesAsync();

        var ctrl = CreateController(db, "owner1");

        // Wrong current password rejected
        Assert.IsType<BadRequestObjectResult>(await ctrl.ChangePassword(new AccountController.ChangeSelfPasswordRequest("WrongPass1", "NewStrong2", "NewStrong2")));

        // Mismatch rejected
        Assert.IsType<BadRequestObjectResult>(await ctrl.ChangePassword(new AccountController.ChangeSelfPasswordRequest("CurrentPass1", "NewStrong2", "Different2")));

        // Weak password rejected
        Assert.IsType<BadRequestObjectResult>(await ctrl.ChangePassword(new AccountController.ChangeSelfPasswordRequest("CurrentPass1", "weak", "weak")));

        // Same as current rejected
        Assert.IsType<BadRequestObjectResult>(await ctrl.ChangePassword(new AccountController.ChangeSelfPasswordRequest("CurrentPass1", "CurrentPass1", "CurrentPass1")));

        // Valid change succeeds
        var okRes = await ctrl.ChangePassword(new AccountController.ChangeSelfPasswordRequest("CurrentPass1", "NewStrong2", "NewStrong2"));
        Assert.IsType<OkObjectResult>(okRes);

        var updated = await db.Owners.SingleAsync(o => o.Username == "owner1");
        Assert.True(hasher.VerifyPassword("NewStrong2", updated.PasswordHash, updated.PasswordSalt));
        Assert.False(hasher.VerifyPassword("CurrentPass1", updated.PasswordHash, updated.PasswordSalt));

        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "SelfPasswordChanged");
        Assert.Equal("owner1", audit.PerformedBy);
        Assert.DoesNotContain("NewStrong2", audit.Description ?? "");
        Assert.DoesNotContain("CurrentPass1", audit.Description ?? "");

        // Logout logs UserLoggedOut
        var logoutRes = await ctrl.Logout();
        Assert.IsType<OkObjectResult>(logoutRes);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "UserLoggedOut" && a.PerformedBy == "owner1"));
    }
}
