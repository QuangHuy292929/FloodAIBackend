using System.ComponentModel.DataAnnotations;
using FloodAI.Api.Authentication;
using FloodAI.Api.Community;
using FloodAI.Business.Accounts;
using FloodAI.Business.Community;
using FloodAI.Business.Moderation;
using FloodAI.Business.Weather;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FloodAI.Api.Controllers;

[ApiController]
[Authorize(Roles = AccountRoles.Admin)]
[Route("api/v1/admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminModerationController(CommunityModerationService moderation, IContentModerationClient contentModeration,
    WeatherService weather, TimeProvider clock) : ControllerBase
{
    public sealed record DecisionRequest([StringLength(1000)] string? Reason);
    public sealed record ResolveRequest(
        [Required, StringLength(16)] string Resolution,
        [Required, StringLength(1000)] string Reason);

    public class TargetQuery : CommunityPageQuery
    {
        [Range(typeof(long), "1", "9223372036854775807")]
        public long? PostId { get; init; }

        [Range(typeof(long), "1", "9223372036854775807")]
        public long? CommentId { get; init; }
    }

    public sealed class ReportHistoryQuery : TargetQuery
    {
        [Range(typeof(long), "1", "9223372036854775807")]
        public long? ReportId { get; init; }

        [StringLength(16)]
        public string? Resolution { get; init; }
    }

    [HttpGet("moderation/queue")]
    public async Task<ActionResult<CommunityPage<ModerationQueueItem>>> GetQueue(
        [FromQuery] CommunityPageQuery query, CancellationToken cancellationToken, [FromQuery] string? kind = null, [FromQuery] bool unassigned = false)
    {
        var normalized = (kind ?? "post").Trim().ToLowerInvariant();
        if (normalized is not ("post" or "comment"))
        {
            ModelState.AddModelError("kind", "Use post or comment.");
            return ValidationProblem(ModelState);
        }
        return await moderation.GetQueueAsync(normalized == "comment", query.Page, query.PageSize,
            cancellationToken, unassigned: unassigned);
    }

    /// <summary>Hàng chờ kèm gợi ý AI. Nếu dịch vụ AI tắt hoặc lỗi, Assessment là null và hàng chờ vẫn trả bình thường.
    /// sort=risk chỉ sắp lại các mục TRONG trang hiện tại (không sắp toàn hàng chờ).</summary>
    [HttpGet("moderation/queue/assessed")]
    public async Task<ActionResult<CommunityPage<AssessedQueueItem>>> GetAssessedQueue(
        [FromQuery] CommunityPageQuery query, CancellationToken cancellationToken, [FromQuery] string? kind = null,
        [FromQuery] bool unassigned = false, [FromQuery] string? sort = null)
    {
        var queue = await GetQueue(query, cancellationToken, kind, unassigned);
        if (queue.Value is not { } page) return queue.Result!;
        using var gate = new SemaphoreSlim(8);
        var now = clock.GetUtcNow();
        // Mỗi khu vực trong trang chỉ lấy dữ liệu thời tiết một lần (có cache ở WeatherService).
        var areaData = await Task.WhenAll(page.Items.Select(i => i.AreaId).Distinct().Select(async areaId =>
        {
            try
            {
                var forecast = await weather.GetForecastAsync(areaId, cancellationToken);
                CurrentWeather? current = null;
                try { current = await weather.GetCurrentAsync(areaId, cancellationToken); }
                catch (Exception e) when (e is WeatherException or HttpRequestException or TaskCanceledException) { }
                return (AreaId: areaId, Forecast: (WeatherForecast?)forecast, Current: current);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested
                && e is WeatherException or HttpRequestException or TaskCanceledException)
            {
                return (AreaId: areaId, Forecast: (WeatherForecast?)null, Current: (CurrentWeather?)null);
            }
        }));
        var byArea = areaData.ToDictionary(x => x.AreaId);
        var assessed = await Task.WhenAll(page.Items.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var text = string.IsNullOrWhiteSpace(item.Title) ? item.Content : item.Title + "\n" + item.Content;
                var assessment = await contentModeration.AssessAsync(text, cancellationToken);
                var data = byArea[item.AreaId];
                var check = ClaimDataCrossCheck.Evaluate(text, data.Forecast, data.Current, now);
                var level = VerificationPolicy.Combine(assessment?.Verification?.Level, check.Status);
                return new AssessedQueueItem(item, assessment, check, level);
            }
            finally { gate.Release(); }
        }));
        IEnumerable<AssessedQueueItem> items = assessed;
        if (string.Equals(sort, "risk", StringComparison.OrdinalIgnoreCase))
            items = assessed.OrderBy(x => Math.Min(x.Assessment?.Priority ?? 3, VerificationPolicy.Priority(x.VerificationLevel)))
                .ThenBy(x => x.Item.Id);
        return new CommunityPage<AssessedQueueItem>(page.Page, page.PageSize, page.HasNextPage, items.ToList());
    }

    public sealed record AssessRequest([Required, StringLength(10000, MinimumLength = 1)] string Text);

    [HttpPost("moderation/assess")]
    [ProducesResponseType(typeof(ContentAssessment), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ContentAssessment>> Assess([FromBody] AssessRequest request, CancellationToken cancellationToken)
    {
        var result = await contentModeration.AssessAsync(request.Text, cancellationToken);
        return result is null ? StatusCode(StatusCodes.Status503ServiceUnavailable) : result;
    }

    [HttpGet("moderation/history")]
    public async Task<ActionResult<CommunityPage<ModerationHistoryItem>>> GetHistory(
        [FromQuery] TargetQuery query, CancellationToken cancellationToken)
    {
        if (!TargetIsValid(query))
        {
            return ValidationProblem(ModelState);
        }
        return await moderation.GetHistoryAsync(query.PostId, query.CommentId, query.Page, query.PageSize,
            cancellationToken);
    }

    [HttpPost("posts/{id:long}/{decision}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> DecidePost(long id, string decision,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DecisionRequest? request,
        CancellationToken cancellationToken) =>
        DecideAsync(id, decision, request, comments: false, cancellationToken);

    [HttpPost("comments/{id:long}/{decision}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> DecideComment(long id, string decision,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DecisionRequest? request,
        CancellationToken cancellationToken) =>
        DecideAsync(id, decision, request, comments: true, cancellationToken);

    [HttpGet("content-reports")]
    public async Task<ActionResult<CommunityPage<ModerationReportItem>>> GetReports(
        [FromQuery] TargetQuery query, CancellationToken cancellationToken)
    {
        if (!TargetIsValid(query))
        {
            return ValidationProblem(ModelState);
        }
        return await moderation.GetReportsAsync(query.PostId, query.CommentId, query.Page, query.PageSize,
            cancellationToken);
    }

    [HttpGet("content-reports/history")]
    public async Task<ActionResult<CommunityPage<ModerationReportHistoryItem>>> GetReportHistory(
        [FromQuery] ReportHistoryQuery query, CancellationToken cancellationToken)
    {
        var resolution = query.Resolution is null ? null : ModerationRequests.ParseResolution(query.Resolution, ModelState);
        if (!TargetIsValid(query) || !ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        return await moderation.GetReportHistoryAsync(query.ReportId, query.PostId, query.CommentId, resolution,
            query.Page, query.PageSize, cancellationToken);
    }

    [HttpPost("content-reports/{id:long}/resolve")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResolveReport(long id, ResolveRequest request, CancellationToken cancellationToken)
    {
        var resolution = ModerationRequests.ParseResolution(request.Resolution, ModelState);
        if (resolution is null)
        {
            return ValidationProblem(ModelState);
        }

        return ToResponse(await moderation.ResolveReportAsync(AccountBearerHandler.GetUserId(User), id,
            resolution, request.Reason.Trim(), cancellationToken));
    }

    private async Task<IActionResult> DecideAsync(
        long id, string decision, DecisionRequest? request, bool comments, CancellationToken cancellationToken)
    {
        var reason = request?.Reason?.Trim();
        var parsed = ModerationRequests.ParseDecision(decision, reason, ModelState);
        if (parsed is null)
            return ValidationProblem(ModelState);

        var adminId = AccountBearerHandler.GetUserId(User);
        var result = comments
            ? await moderation.DecideCommentAsync(adminId, id, parsed.Value, reason, cancellationToken)
            : await moderation.DecidePostAsync(adminId, id, parsed.Value, reason, cancellationToken);
        return ToResponse(result);
    }

    private bool TargetIsValid(TargetQuery query)
    {
        if (query.PostId.HasValue && query.CommentId.HasValue)
        {
            ModelState.AddModelError("$", "Filter by either postId or commentId.");
            return false;
        }
        return true;
    }

    private IActionResult ToResponse(ModerationResult result) => result switch
    {
        ModerationResult.Applied => NoContent(),
        ModerationResult.NotFound => NotFound(),
        _ => Problem(detail: "The current state does not allow this action.", statusCode: StatusCodes.Status409Conflict)
    };
}
