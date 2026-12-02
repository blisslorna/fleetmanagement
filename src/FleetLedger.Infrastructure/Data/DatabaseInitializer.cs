using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace FleetLedger.Infrastructure.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(FleetLedgerDbContext context, bool seedSampleData = true)
    {
        if (context.Database.IsRelational())
        {
            await context.Database.MigrateAsync();
        }
        else
        {
            await context.Database.EnsureCreatedAsync();
        }

        await DatabaseSeeder.SeedReferenceDataAsync(context);

        if (seedSampleData)
        {
            await DatabaseSeeder.SeedDevelopmentSampleDataAsync(context);
        }
    }
}
