using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using FleetLedger.Application.Interfaces;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Web.Services;

public class HolidayDecisionNotificationWorker(IServiceProvider serviceProvider, IAppLogger logger) : BackgroundService
{
    private readonly IServiceProvider _serviceProvider = serviceProvider;
    private readonly IAppLogger _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunSafeCycleAsync(stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunSafeCycleAsync(stoppingToken);
        }
    }

    private async Task RunSafeCycleAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<HolidayDecisionProcessor>();
            await processor.ProcessAsync(stoppingToken: stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogError("Holiday decision notification/fallback worker cycle failed.", ex, "HolidayDecision", "Worker");
        }
    }
}
