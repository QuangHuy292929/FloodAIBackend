using FloodAI.Business.Forecasting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FloodAI.Api.Controllers;

[ApiController]
[Route("api/v1/flow-forecasts")]
[EnableRateLimiting(RateLimitPolicy)]
public sealed class DirectFlowForecastsController(DirectFlowForecastService forecasts) : ControllerBase
{
    public const string RateLimitPolicy = "direct-flow-forecasts";

    [HttpGet("{stationCode}")]
    [ProducesResponseType<DirectFlowForecast>(StatusCodes.Status200OK, "application/json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<ActionResult<DirectFlowForecast>> Get(string stationCode, CancellationToken cancellationToken)
    {
        var location = forecasts.FindLocation(stationCode);
        if (location is null)
        {
            return Problem(detail: "Unknown GloFAS reference station.", statusCode: StatusCodes.Status404NotFound);
        }

        if (!location.SupportsDirectFlow)
        {
            return Problem(detail: "Forecast location is not active.", statusCode: StatusCodes.Status422UnprocessableEntity,
                extensions: new Dictionary<string, object?> { ["locationStatus"] = location.Status,
                    ["thresholdStatus"] = location.ThresholdStatus, ["gridVerificationStatus"] = location.GridVerificationStatus });
        }

        try
        {
            return await forecasts.GetAsync(stationCode, cancellationToken);
        }
        catch (FlowForecastUnavailableException error)
        {
            return Problem(detail: error.Message, statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["dataQuality"] = error.DataQuality });
        }
    }
}

