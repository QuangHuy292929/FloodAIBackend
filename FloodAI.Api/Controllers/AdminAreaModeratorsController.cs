using FloodAI.Api.Authentication;
using FloodAI.Business.Accounts;
using FloodAI.Business.Community;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FloodAI.Api.Controllers;

[ApiController]
[Authorize(Roles = AccountRoles.Admin)]
[Route("api/v1/admin/areas/{areaId:long:min(1)}/moderators")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public sealed class AdminAreaModeratorsController(AreaModeratorAssignmentService assignments) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AreaModeratorAssignmentView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<AreaModeratorAssignmentView>>> Get(
        long areaId, CancellationToken cancellationToken)
    {
        var items = await assignments.GetAsync(areaId, cancellationToken);
        return items is null ? NotFound() : Ok(items);
    }

    [HttpPut("{userId:long:min(1)}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Assign(long areaId, long userId, CancellationToken cancellationToken) =>
        await assignments.AssignAsync(AccountBearerHandler.GetUserId(User), areaId, userId, cancellationToken)
            ? NoContent() : NotFound();

    [HttpDelete("{userId:long:min(1)}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(long areaId, long userId, CancellationToken cancellationToken)
    {
        await assignments.RevokeAsync(AccountBearerHandler.GetUserId(User), areaId, userId, cancellationToken);
        return NoContent();
    }
}
