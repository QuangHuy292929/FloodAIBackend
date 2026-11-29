using System.ComponentModel.DataAnnotations;
using FloodAI.Business.Forecasting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FloodAI.Api.Controllers;

public sealed record ForecastBasinDetail(ForecastBasin Basin, IReadOnlyList<ForecastLocation> Locations);
public sealed record ForecastLocationSummary(string LocationCode, string DisplayName, string LocationStatus,
    string ForecastStatus, FlowForecastSummary? Summary, FlowForecastQuality? DataQuality)
{
    public DateTimeOffset? FetchedAt { get; init; }
}
public sealed record ForecastBasinSummary(string BasinCode, IReadOnlyList<ForecastLocationSummary> Locations);
public sealed record AreaHydrology(string AreaCode, string MappingStatus, string ImpactStatus,
    IReadOnlyList<AreaBasinLink> Associations, IReadOnlyList<ForecastBasinDetail> Basins,
    IReadOnlyList<string> Limitations);

[ApiController]
[Route("api/v1")]
[EnableRateLimiting(DirectFlowForecastsController.RateLimitPolicy)]
public sealed class ForecastGeographyController(ForecastLocationRegistry registry, DirectFlowForecastService forecasts)
    : ControllerBase
{
    [HttpGet("river-basins")]
    [ProducesResponseType<ForecastBasin[]>(StatusCodes.Status200OK, "application/json")]
    public ForecastBasin[] Basins([FromQuery] string? countryCode, [FromQuery] string? areaCode,
        [FromQuery] string? status, [FromQuery, Range(1, int.MaxValue)] int? page,
        [FromQuery, Range(1, 100)] int? pageSize)
    {
        var mappedBasins = MappedBasins(areaCode);
        var items = registry.Basins.Where(basin => (countryCode is null || basin.CountryCode == countryCode)
            && (mappedBasins is null || mappedBasins.Contains(basin.Code))
            && (status is null || basin.Status == status));
        return Page(items.Select(WithAvailability), page, pageSize);
    }

    [HttpGet("river-basins/{basinCode}")]
    [ProducesResponseType<ForecastBasinDetail>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<ForecastBasinDetail> Basin(string basinCode) =>
        registry.FindBasin(basinCode) is { } basin ? Detail(basin) : NotFound();

    [HttpGet("forecast-locations")]
    [ProducesResponseType<ForecastLocation[]>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<ForecastLocation[]> Locations([FromQuery] string? basinCode, [FromQuery] string? areaCode,
        [FromQuery] string? status, [FromQuery] string? provider, [FromQuery] string? capability,
        [FromQuery] string? branchCode, [FromQuery, Range(1, int.MaxValue)] int? page,
        [FromQuery, Range(1, 100)] int? pageSize)
    {
        if (basinCode is not null && registry.FindBasin(basinCode) is null) return NotFound();
        var mappedBasins = MappedBasins(areaCode);
        var items = registry.Locations.Where(location => (basinCode is null || location.BasinCode == basinCode)
            && (branchCode is null || location.RiverBranchCode == branchCode)
            && (mappedBasins is null || mappedBasins.Contains(location.BasinCode))
            && (status is null || location.Status == status)
            && (provider is null || location.Provider == provider)
            && (capability is null || location.Capabilities.Contains(capability, StringComparer.Ordinal)));
        return Page(items, page, pageSize);
    }

    [HttpGet("forecast-locations/{locationCode}")]
    [ProducesResponseType<ForecastLocation>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<ForecastLocation> Location(string locationCode) =>
        registry.FindLocation(locationCode) is { } location ? location : NotFound();

    [HttpGet("river-basins/{basinCode}/flow-summary")]
    [ProducesResponseType<ForecastBasinSummary>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ForecastBasinSummary>> Summary(string basinCode, CancellationToken cancellationToken)
    {
        if (registry.FindBasin(basinCode) is not { } basin) return NotFound();
        var results = await Task.WhenAll(Detail(basin).Locations.Select(async location =>
        {
            if (!location.SupportsDirectFlow)
                return new ForecastLocationSummary(location.Code, location.Name, location.Status,
                    "NOT_SUPPORTED", null, null);
            try
            {
                var item = await forecasts.GetAsync(location.Code, cancellationToken);
                return new ForecastLocationSummary(location.Code, location.Name, location.Status,
                    item.DataQuality?.Status ?? "UNKNOWN", item.Summary, item.DataQuality) { FetchedAt = item.FetchedAt };
            }
            catch (FlowForecastUnavailableException error)
            {
                return new ForecastLocationSummary(location.Code, location.Name, location.Status,
                    "UNAVAILABLE", null, error.DataQuality);
            }
        }));
        return new ForecastBasinSummary(basinCode, results);
    }

    [HttpGet("areas/{areaCode}/hydrology")]
    [ProducesResponseType<AreaHydrology>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public ActionResult<AreaHydrology> Area(string areaCode)
    {
        if (!ForecastLocationRegistry.ValidCode(areaCode)) return BadRequest();
        var links = registry.Areas.Where(link => link.AreaCode == areaCode).ToArray();
        var mapped = links.Select(link => link.BasinCode).Distinct().Select(code => Detail(registry.FindBasin(code)!)).ToArray();
        return new AreaHydrology(areaCode, links.Length == 0 ? "UNMAPPED" : "VERIFIED_REFERENCE_ASSOCIATION",
            "NOT_EVALUATED", links, mapped, ["GEOGRAPHIC_REFERENCE_ONLY", "NO_ADMINISTRATIVE_AREA_FLOOD_SIGNAL"]);
    }

    private ForecastBasinDetail Detail(ForecastBasin basin) => new(WithAvailability(basin),
        registry.Locations.Where(location => location.BasinCode == basin.Code).ToArray());

    private ForecastBasin WithAvailability(ForecastBasin basin) => basin with
    {
        SupportedLocationCount = registry.Locations.Count(location => location.BasinCode == basin.Code
            && location.SupportsDirectFlow)
    };

    private HashSet<string>? MappedBasins(string? areaCode) => areaCode is null ? null : registry.Areas
        .Where(link => link.AreaCode == areaCode).Select(link => link.BasinCode).ToHashSet(StringComparer.Ordinal);

    private static T[] Page<T>(IEnumerable<T> items, int? page, int? pageSize)
    {
        if (page is null && pageSize is null)
            return items.ToArray();

        var size = pageSize ?? 20;
        var offset = ((long)(page ?? 1) - 1) * size;
        return offset > int.MaxValue ? [] : items.Skip((int)offset).Take(size).ToArray();
    }
}
