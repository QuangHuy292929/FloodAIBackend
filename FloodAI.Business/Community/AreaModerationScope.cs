using FloodAI.Business.Accounts;
using FloodAI.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Business.Community;

public sealed class AreaModerationScope(FloodAiDbContext dbContext)
{
    public IQueryable<long> AreaIds(long? moderatorId) => dbContext.Database.SqlQuery<long>($"""
        SELECT scoped.id AS "Value"
        FROM (
            WITH RECURSIVE scoped(id) AS (
                SELECT area.id
                FROM area_moderator_assignments AS assignment
                JOIN areas AS area ON area.id = assignment.area_id
                JOIN users AS moderator ON moderator.id = assignment.user_id
                WHERE assignment.revoked_at IS NULL AND area.is_active
                    AND moderator.status = {AccountStatuses.Active} AND moderator.role = {AccountRoles.User}
                    AND ({moderatorId == null} OR assignment.user_id = {moderatorId.GetValueOrDefault()})
                UNION
                SELECT child.id
                FROM areas AS child JOIN scoped ON child.parent_id = scoped.id
                WHERE child.is_active
            )
            SELECT id FROM scoped
        ) AS scoped
        """);

    public Task<bool> CanModerateAsync(long moderatorId, long areaId, CancellationToken cancellationToken) =>
        AreaIds(moderatorId).AnyAsync(id => id == areaId, cancellationToken);
}
