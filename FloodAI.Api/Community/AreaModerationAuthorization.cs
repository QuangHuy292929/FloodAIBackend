using FloodAI.Api.Authentication;
using FloodAI.Business.Accounts;
using FloodAI.Business.Community;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Api.Community;

internal sealed class AreaModerationRequirement : IAuthorizationRequirement
{
    public const string Policy = "AreaModeration";
}

internal sealed class AreaModerationAuthorization(AreaModerationScope scope)
    : AuthorizationHandler<AreaModerationRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, AreaModerationRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
            return;

        var cancellationToken = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        if (context.User.IsInRole(AccountRoles.Admin) ||
            await scope.AreaIds(AccountBearerHandler.GetUserId(context.User)).AnyAsync(cancellationToken))
        {
            context.Succeed(requirement);
        }
    }
}
