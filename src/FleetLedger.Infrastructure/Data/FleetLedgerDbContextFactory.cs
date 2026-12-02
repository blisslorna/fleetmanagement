using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FleetLedger.Infrastructure.Data;

public class FleetLedgerDbContextFactory : IDesignTimeDbContextFactory<FleetLedgerDbContext>
{
    public FleetLedgerDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<FleetLedgerDbContext>();
        string connectionString = "Server=localhost;Port=3306;Database=fleetledgerdb;User=root;Password=1234;TreatTinyAsBoolean=true;";

        optionsBuilder.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString));

        return new FleetLedgerDbContext(optionsBuilder.Options);
    }
}
