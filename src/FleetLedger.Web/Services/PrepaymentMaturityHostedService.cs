using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Services;

public class PrepaymentMaturityHostedService(IServiceProvider serviceProvider, IAppLogger logger) : BackgroundService
{
    private readonly IServiceProvider _serviceProvider = serviceProvider;
    private readonly IAppLogger _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunMaturitySweepAsync();

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunMaturitySweepAsync();
        }
    }

    private async Task RunMaturitySweepAsync()
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var prepaymentService = scope.ServiceProvider.GetRequiredService<IVehiclePrepaymentService>();
            var res = await prepaymentService.MatureEligiblePrepaymentsAsync(null, null, "SystemAutoMaturity");
            if (res.IsSuccess && res.Value != null && res.Value.TotalRevenueRecognized > 0m)
            {
                _logger.LogInfo($"Auto-matured KES {res.Value.TotalRevenueRecognized:N2} of due vehicle prepayments into earned revenue.", "Prepayment", "AutoMaturity");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("Automatic prepayment maturity sweep failed.", ex, "Prepayment", "AutoMaturity");
        }
    }
}
