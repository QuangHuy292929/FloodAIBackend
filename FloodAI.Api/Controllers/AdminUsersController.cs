using System.ComponentModel.DataAnnotations;
using FloodAI.Business.Accounts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FloodAI.Api.Controllers;

[ApiController]
[Authorize(Roles = AccountRoles.Admin)]
[Route("api/v1/admin/users")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public sealed class AdminUsersController(AccountService accounts) : ControllerBase
{
    public sealed class UserListQuery
    {
        [StringLength(254)]
        public string? Search { get; init; }

        [StringLength(16)]
        public string? Role { get; init; }

        [StringLength(16)]
        public string? Status { get; init; }

        [Range(1, 100000)]
        public int Page { get; init; } = 1;

        [Range(1, 50)]
        public int PageSize { get; init; } = 20;
    }

    public sealed record ChangeStatusRequest([Required] bool? Locked);

    [HttpGet]
    [ProducesResponseType<AccountProfilePage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AccountProfilePage>> List(
        [FromQuery] UserListQuery query, CancellationToken cancellationToken)
    {
        var role = query.Role?.Trim().ToUpperInvariant();
        var status = query.Status?.Trim().ToUpperInvariant();
        if (role is not (null or AccountRoles.User or AccountRoles.Admin))
            ModelState.AddModelError("role", "Use USER or ADMIN.");
        if (status is not (null or AccountStatuses.Active or AccountStatuses.Locked))
            ModelState.AddModelError("status", "Use ACTIVE or LOCKED.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        return await accounts.ListProfilesAsync(query.Search, role, status, query.Page, query.PageSize, cancellationToken);
    }

    [HttpGet("{id:long:min(1)}")]
    [ProducesResponseType<AccountProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountProfile>> Get(long id, CancellationToken cancellationToken)
    {
        var profile = await accounts.GetProfileAsync(id, cancellationToken);
        return profile is null ? NotFound() : Ok(profile);
    }

    [HttpPatch("{id:long}/status")]
    [ProducesResponseType<AccountProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountProfile>> ChangeStatus(long id, ChangeStatusRequest request,
        CancellationToken cancellationToken)
    {
        var profile = await accounts.SetUserLockAsync(id, request.Locked!.Value, cancellationToken);
        if (profile is null)
        {
            return NotFound();
        }
        return profile;
    }
}
