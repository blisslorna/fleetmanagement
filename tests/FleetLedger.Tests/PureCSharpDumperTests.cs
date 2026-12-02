using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Tests;

public class PureCSharpDumperTests
{
    [Fact]
    public async Task GenerateSql_PreservesTableStructureAndData()
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase("PureDumperTestDb_" + Guid.NewGuid().ToString("N"))
            .Options;

        using var dbContext = new FleetLedgerDbContext(options);

        // Seed sample data
        dbContext.Vehicles.Add(new Vehicle
        {
            RegistrationNumber = "KDE 999Z",
            Make = "Isuzu",
            Model = "NQR",
            Status = VehicleStatus.Active,
            ExpectedDailyRemittance = 15000m
        });

        dbContext.SystemSettings.Add(new SystemSetting
        {
            SettingKey = "DefaultCurrency",
            SettingValue = "KES"
        });

        await dbContext.SaveChangesAsync();

        var dumper = new MySqlMetadataDumper(dbContext);
        var (sqlScript, tableCount) = await dumper.DumpDatabaseAsync();

        Assert.False(string.IsNullOrWhiteSpace(sqlScript));
        Assert.True(tableCount > 0);

        // Verify key structural markers
        Assert.Contains("SET FOREIGN_KEY_CHECKS = 0;", sqlScript);
        Assert.Contains("SET FOREIGN_KEY_CHECKS = 1;", sqlScript);
        Assert.Contains("CREATE TABLE `vehicles`", sqlScript);
        Assert.Contains("CREATE TABLE `system_settings`", sqlScript);
        Assert.Contains("PRIMARY KEY", sqlScript);
        Assert.Contains("KDE 999Z", sqlScript);
        Assert.Contains("DefaultCurrency", sqlScript);
    }
}
