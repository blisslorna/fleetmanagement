using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class DriverAliasValidationTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public void NormalizeAlias_StripsPunctuation_UppercasesAndCollapsesWhitespace()
    {
        string raw1 = "  john   kamau.  ";
        string raw2 = "Mwangi, Peter - MPESA";
        string raw3 = "O'Tieno   David!";

        Assert.Equal("JOHN KAMAU", DriverService.NormalizeAlias(raw1));
        Assert.Equal("MWANGI PETER MPESA", DriverService.NormalizeAlias(raw2));
        Assert.Equal("O TIENO DAVID", DriverService.NormalizeAlias(raw3));
    }

    [Fact]
    public async Task DuplicateNormalizedAlias_AcrossDifferentDrivers_IsStrictlyRejected()
    {
        using var context = CreateInMemoryDbContext(nameof(DuplicateNormalizedAlias_AcrossDifferentDrivers_IsStrictlyRejected));
        var audit = new AuditService(context);
        var driverService = new DriverService(context, audit);

        var driver1 = new Driver { Id = 1, FullName = "John Kamau", NationalId = "111", PhoneNumber = "071" };
        var driver2 = new Driver { Id = 2, FullName = "James Kamau", NationalId = "222", PhoneNumber = "072" };
        context.Drivers.AddRange(driver1, driver2);

        // Driver 1 registers alias "J KAMAU"
        context.DriverPaymentNames.Add(new DriverPaymentName
        {
            DriverId = driver1.Id,
            RecognizedName = "J KAMAU",
            NormalizedName = "J KAMAU",
            IsPrimary = true
        });
        await context.SaveChangesAsync();

        // Driver 2 attempts to register duplicate alias "J. Kamau" which normalizes to "J KAMAU"
        var addResult = await driverService.AddAliasAsync(driver2.Id, "J. Kamau");

        Assert.False(addResult.IsSuccess);
        Assert.Contains("already assigned to driver 'John Kamau'", addResult.ErrorMessage);
        Assert.Contains("strictly prohibited", addResult.ErrorMessage);
    }

    [Fact]
    public async Task SettingNewPrimaryAlias_DemotesPreviousPrimaryAlias()
    {
        using var context = CreateInMemoryDbContext(nameof(SettingNewPrimaryAlias_DemotesPreviousPrimaryAlias));
        var audit = new AuditService(context);
        var driverService = new DriverService(context, audit);

        var driver = new Driver { Id = 1, FullName = "Peter Mwangi", NationalId = "333", PhoneNumber = "073" };
        context.Drivers.Add(driver);

        var alias1 = new DriverPaymentName { DriverId = driver.Id, RecognizedName = "PETER MWANGI", NormalizedName = "PETER MWANGI", IsPrimary = true };
        context.DriverPaymentNames.Add(alias1);
        await context.SaveChangesAsync();

        // Add second alias and mark as primary
        var addResult = await driverService.AddAliasAsync(driver.Id, "P MWANGI", isPrimary: true);
        Assert.True(addResult.IsSuccess);

        var updatedAlias1 = await context.DriverPaymentNames.FindAsync(alias1.Id);
        var updatedAlias2 = await context.DriverPaymentNames.FindAsync(addResult.Value!.Id);

        Assert.False(updatedAlias1!.IsPrimary);
        Assert.True(updatedAlias2!.IsPrimary);
    }

    [Fact]
    public async Task RemovingPrimaryAlias_PromotesNextAliasToPrimary()
    {
        using var context = CreateInMemoryDbContext(nameof(RemovingPrimaryAlias_PromotesNextAliasToPrimary));
        var audit = new AuditService(context);
        var driverService = new DriverService(context, audit);

        var driver = new Driver { Id = 1, FullName = "David Otieno", NationalId = "444", PhoneNumber = "074" };
        context.Drivers.Add(driver);

        var alias1 = new DriverPaymentName { DriverId = driver.Id, RecognizedName = "DAVID OTIENO", NormalizedName = "DAVID OTIENO", IsPrimary = true };
        var alias2 = new DriverPaymentName { DriverId = driver.Id, RecognizedName = "OTIENO D", NormalizedName = "OTIENO D", IsPrimary = false };
        context.DriverPaymentNames.AddRange(alias1, alias2);
        await context.SaveChangesAsync();

        // Remove primary alias1
        var removeResult = await driverService.RemoveAliasAsync(alias1.Id);
        Assert.True(removeResult.IsSuccess);

        var remainingAlias = await context.DriverPaymentNames.FindAsync(alias2.Id);
        Assert.NotNull(remainingAlias);
        Assert.True(remainingAlias!.IsPrimary);
    }
}
