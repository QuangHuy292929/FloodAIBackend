using FloodAI.Api.Authentication;
using FloodAI.Api.Community;
using FloodAI.Business.Accounts;
using FloodAI.Business.Community;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FloodAI.Api.Controllers;

[ApiController]
[Authorize(Policy = AreaModerationRequirement.Policy)]
[Route("api/v1/moderation")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public sealed class AreaModerationController(CommunityModerationService moderation, CommunityMediaService media)
    : ControllerBase
{
    private long ActorId => AccountBearerHandler.GetUserId(User);
    private bool IsAreaScoped => !User.IsInRole(AccountRoles.Admin);
    private long? ModeratorId => IsAreaScoped ? ActorId : null;

    [HttpGet("queue")]
    [ProducesResponseType<CommunityPage<ModerationQueueItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CommunityPage<ModerationQueueItem>>> GetQueue(
        [FromQuery] CommunityPageQuery query, CancellationToken cancellationToken, [FromQuery] string? kind = null)
    {
        var normalized = (kind ?? "post").Trim().ToLowerInvariant();
        if (normalized is not ("post" or "comment"))
        {
            ModelState.AddModelError("kind", "Use post or comment.");
            return ValidationProblem(ModelState);
        }

        return await moderation.GetQueueAsync(normalized == "comment", query.Page, query.PageSize,
            cancellationToken, ModeratorId);
    }

    [HttpPost("posts/{id:long}/{decision}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> DecidePost(long id, string decision,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ModerationDecisionRequest? request,
        CancellationToken cancellationToken) => DecideAsync(id, decision, request, false, cancellationToken);

    [HttpPost("comments/{id:long}/{decision}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> DecideComment(long id, string decision,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ModerationDecisionRequest? request,
        CancellationToken cancellationToken) => DecideAsync(id, decision, request, true, cancellationToken);

    [HttpGet("reports")]
    [ProducesResponseType<CommunityPage<ModerationReportItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<CommunityPage<ModerationReportItem>> GetReports(
        [FromQuery] CommunityPageQuery query, CancellationToken cancellationToken) =>
        moderation.GetReportsAsync(null, null, query.Page, query.PageSize, cancellationToken, ModeratorId);

    [HttpPost("reports/{id:long}/resolve")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResolveReport(long id, ModerationResolveRequest request,
        CancellationToken cancellationToken)
    {
        var resolution = ModerationRequests.ParseResolution(request.Resolution, ModelState);
        if (resolution is null)
            return ValidationProblem(ModelState);

        return ToResponse(await moderation.ResolveReportAsync(ActorId, id, resolution, request.Reason.Trim(),
            cancellationToken, IsAreaScoped));
    }

    [HttpGet("posts/{postId:long}/media/{mediaId:long}")]
    [Produces("image/jpeg", "image/png", "image/webp")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMedia(long postId, long mediaId, CancellationToken cancellationToken)
    {
        var image = await media.OpenForModerationAsync(postId, mediaId, ModeratorId, cancellationToken);
        if (image is null)
            return NotFound();

        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image.Value.Content, image.Value.MediaType);
    }

    private async Task<IActionResult> DecideAsync(long id, string decision, ModerationDecisionRequest? request,
        bool comments, CancellationToken cancellationToken)
    {
        var reason = request?.Reason?.Trim();
        var parsed = ModerationRequests.ParseDecision(decision, reason, ModelState);
        if (parsed is null)
            return ValidationProblem(ModelState);

        var result = comments
            ? await moderation.DecideCommentAsync(ActorId, id, parsed.Value, reason, cancellationToken, IsAreaScoped)
            : await moderation.DecidePostAsync(ActorId, id, parsed.Value, reason, cancellationToken, IsAreaScoped);
        return ToResponse(result);
    }

    private IActionResult ToResponse(ModerationResult result) => result switch
    {
        ModerationResult.Applied => NoContent(),
        ModerationResult.NotFound => NotFound(),
        ModerationResult.Forbidden => Problem(detail: "Another moderator must handle this item.",
            statusCode: StatusCodes.Status403Forbidden),
        _ => Problem(detail: "The current state does not allow this action.", statusCode: StatusCodes.Status409Conflict)
    };
}
