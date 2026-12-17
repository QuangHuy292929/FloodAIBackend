using FloodAI.Business.Forecasting;

namespace FloodAI.Business.Weather;

public sealed class WeatherSimulation
{
    private readonly Dictionary<string, (HeavyRainScenario Rain, FlowGrid? Grid)> areas =
        new(StringComparer.Ordinal);

    public WeatherSimulation(ForecastLocationRegistry registry, bool haiPhongHeavyRain, bool forecastAreasHeavyRain)
    {
        if (forecastAreasHeavyRain)
        {
            var gridsByBasin = registry.Locations.Where(location => location.SupportsDirectFlow)
                .OrderBy(location => location.Code, StringComparer.Ordinal)
                .ToLookup(location => location.BasinCode, location => location.VerifiedGrid, StringComparer.Ordinal);
            foreach (var link in registry.Areas.OrderBy(link => link.BasinCode, StringComparer.Ordinal))
            {
                if (!areas.ContainsKey(link.AreaCode) && gridsByBasin[link.BasinCode].FirstOrDefault() is { } grid)
                    areas.Add(link.AreaCode, (new HeavyRainScenario(), grid));
            }
        }

        ForecastAreaCodes = areas.Keys.ToArray();
        if (haiPhongHeavyRain && !areas.ContainsKey("hai_phong"))
            areas.Add("hai_phong", (new HeavyRainScenario(), null));
    }

    internal string[] ForecastAreaCodes { get; }

    internal (HeavyRainScenario? Rain, FlowGrid? Grid) FindArea(string areaCode) =>
        areas.TryGetValue(areaCode, out var area) ? area : (null, null);
}
