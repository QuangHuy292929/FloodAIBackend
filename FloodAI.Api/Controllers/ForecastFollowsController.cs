using FloodAI.Api.Authentication;
using FloodAI.Business.Forecasting;
using FloodAI.Business.Follows;
using FloodAI.DataAccess;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Api.Controllers;

public sealed record UserFollows(IReadOnlyList<FollowedArea> Areas, IReadOnlyList<ForecastFollow> Forecasts);

[ApiController]
[Authorize]
[Route("api/v1/me/follows")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ForecastFollowsController(ForecastFollowService forecasts, FollowService follows, FloodAiDbContext db)
    : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<UserFollows>(StatusCodes.Status200OK)]
    public async Task<UserFollows> Get(CancellationToken cancellationToken)
    {
        var userId = AccountBearerHandler.GetUserId(User);
        return new UserFollows(await follows.GetAreasAsync(userId, cancellationToken),
            await forecasts.GetAsync(userId, cancellationToken));
    }

    [HttpPut("{targetType}/{targetCode}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Put(string targetType, string targetCode, CancellationToken cancellationToken)
    {
        if (!ValidTarget(targetType, targetCode))
            return BadRequest();

        var userId = AccountBearerHandler.GetUserId(User);
        var added = targetType == "AREA"
            ? await FindAreaIdAsync(targetCode, cancellationToken) is { } areaId
                && await follows.FollowAreaAsync(userId, areaId, cancellationToken)
            : await forecasts.FollowAsync(userId, targetType, targetCode, cancellationToken);
        return added ? NoContent() : NotFound();
    }

    [HttpDelete("{targetType}/{targetCode}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Delete(string targetType, string targetCode, CancellationToken cancellationToken)
    {
        if (!ValidTarget(targetType, targetCode))
            return BadRequest();

        var userId = AccountBearerHandler.GetUserId(User);
        if (targetType == "AREA")
        {
            if (await FindAreaIdAsync(targetCode, cancellationToken) is { } areaId)
                await follows.UnfollowAreaAsync(userId, areaId, cancellationToken);
        }
        else
        {
            await forecasts.UnfollowAsync(userId, targetType, targetCode, cancellationToken);
        }
        return NoContent();
    }

    private static bool ValidTarget(string type, string code) =>
        type is "AREA" or ForecastFollowService.Basin or ForecastFollowService.Location
        && code.Length <= 64 && ForecastLocationRegistry.ValidCode(code);

    private Task<long?> FindAreaIdAsync(string code, CancellationToken cancellationToken) =>
        db.Areas.Where(item => item.Code == code).Select(item => (long?)item.Id).SingleOrDefaultAsync(cancellationToken);
}
