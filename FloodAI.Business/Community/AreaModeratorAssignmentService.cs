using FloodAI.Business.Accounts;
using FloodAI.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Business.Community;

public sealed record AreaModeratorAssignmentView(long UserId, string DisplayName, long AreaId,
    long AssignedById, DateTimeOffset AssignedAt);

public sealed class AreaModeratorAssignmentService(FloodAiDbContext dbContext)
{
    public async Task<IReadOnlyList<AreaModeratorAssignmentView>?> GetAsync(long areaId, CancellationToken cancellationToken)
    {
        if (!await dbContext.Areas.AnyAsync(area => area.Id == areaId, cancellationToken))
            return null;

        return await dbContext.AreaModeratorAssignments.AsNoTracking()
            .Where(assignment => assignment.AreaId == areaId && assignment.RevokedAt == null)
            .OrderBy(assignment => assignment.UserId)
            .Select(assignment => new AreaModeratorAssignmentView(assignment.UserId, assignment.User.DisplayName,
                assignment.AreaId, assignment.AssignedById, assignment.AssignedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> AssignAsync(long adminId, long areaId, long userId, CancellationToken cancellationToken)
    {
        var result = await dbContext.Database.SqlQuery<bool>($"""
            WITH eligible AS (
                SELECT a.id AS area_id, u.id AS user_id
                FROM areas AS a CROSS JOIN users AS u
                WHERE a.id = {areaId} AND a.is_active
                    AND u.id = {userId} AND u.status = {AccountStatuses.Active} AND u.role = {AccountRoles.User}
            ), inserted AS (
                INSERT INTO area_moderator_assignments (area_id, user_id, assigned_by_id)
                SELECT area_id, user_id, {adminId} FROM eligible
                ON CONFLICT (user_id, area_id) WHERE revoked_at IS NULL DO NOTHING
            )
            SELECT EXISTS (SELECT 1 FROM eligible) AS "Value"
            """).ToListAsync(cancellationToken);

        return result.Single();
    }

    public Task RevokeAsync(long adminId, long areaId, long userId, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE area_moderator_assignments
            SET revoked_at = GREATEST(clock_timestamp(), assigned_at), revoked_by_id = {adminId}
            WHERE area_id = {areaId} AND user_id = {userId} AND revoked_at IS NULL
            """, cancellationToken);
}
