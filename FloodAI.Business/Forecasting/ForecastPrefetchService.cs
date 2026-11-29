using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FloodAI.Business.Forecasting;

public sealed class ForecastPrefetchService(ForecastLocationRegistry registry, DirectFlowForecastService forecast,
    IOptions<DirectFlowOptions> configuration, ILogger<ForecastPrefetchService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = configuration.Value;
        if (!options.PrefetchEnabled) return;
        using var timer = new PeriodicTimer(options.PrefetchInterval);
        do
        {
            foreach (var location in registry.Locations.Where(location => location.SupportsDirectFlow))
            {
                try
                {
                    await forecast.GetAsync(location.Code, stoppingToken);
                }
                catch (FlowForecastUnavailableException error)
                {
                    logger.LogInformation(error, "Forecast prefetch unavailable for {LocationCode}.", location.Code);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

