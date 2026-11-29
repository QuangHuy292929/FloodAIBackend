using FloodAI.DataAccess;
using FloodAI.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Business.Community;

public sealed class CommunityModerationService(FloodAiDbContext dbContext, AreaModerationScope scope)
{
    public Task<CommunityPage<ModerationQueueItem>> GetQueueAsync(
        bool comments, int page, int pageSize, CancellationToken cancellationToken,
        long? moderatorId = null, bool unassigned = false)
    {
        var areas = moderatorId.HasValue || unassigned ? scope.AreaIds(moderatorId) : null;
        var items = comments ? PendingComments(areas, unassigned) : PendingPosts(areas, unassigned);
        return items.PageAsync(page, pageSize, cancellationToken);
    }

    public Task<CommunityPage<ModerationHistoryItem>> GetHistoryAsync(
        long? postId, long? commentId, int page, int pageSize, CancellationToken cancellationToken) =>
        dbContext.ModerationActions.AsNoTracking()
            .Where(action => (postId == null || action.PostId == postId) &&
                             (commentId == null || action.CommentId == commentId))
            .OrderByDescending(action => action.CreatedAt).ThenByDescending(action => action.Id)
            .Select(action => new ModerationHistoryItem(action.Id, action.AdminId, action.PostId, action.CommentId,
                action.Action, action.Reason, action.CreatedAt))
            .PageAsync(page, pageSize, cancellationToken);

    public async Task<ModerationResult> DecidePostAsync(long adminId, long postId, ModerationDecision decision,
        string? reason, CancellationToken cancellationToken, bool areaScoped = false)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var post = await LockPostAsync(postId, cancellationToken);
        if (post is null || post.DeletedAt is not null ||
            (areaScoped && !await scope.CanModerateAsync(adminId, post.AreaId, cancellationToken)))
        {
            return ModerationResult.NotFound;
        }
        if (areaScoped && (post.AuthorId == adminId ||
            await HasReportedAsync(adminId, post.Id, null, cancellationToken)))
        {
            return ModerationResult.Forbidden;
        }

        var state = NextState(post.ModerationStatus, decision);
        if (state is null || (decision == ModerationDecision.Approve &&
            !await dbContext.Areas.AnyAsync(area => area.Id == post.AreaId && area.IsActive, cancellationToken)))
        {
            return ModerationResult.Conflict;
        }

        post.ModerationStatus = state;
        post.PublishedAt = PublicationTime(state);
        await SaveDecisionAsync(adminId, post.Id, null, decision, reason, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ModerationResult.Applied;
    }

    public async Task<ModerationResult> DecideCommentAsync(long adminId, long commentId, ModerationDecision decision,
        string? reason, CancellationToken cancellationToken, bool areaScoped = false)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var postId = await dbContext.PostComments.Where(comment => comment.Id == commentId && comment.DeletedAt == null)
            .Select(comment => (long?)comment.PostId).SingleOrDefaultAsync(cancellationToken);
        if (postId is null)
            return ModerationResult.NotFound;

        // Lock the parent first so a concurrent edit cannot move the comment to another area.
        var post = await LockPostAsync(postId.Value, cancellationToken);
        if (post is null || post.DeletedAt is not null ||
            (areaScoped && !await scope.CanModerateAsync(adminId, post.AreaId, cancellationToken)))
        {
            return ModerationResult.NotFound;
        }

        var comment = await dbContext.PostComments.FromSqlInterpolated($"""
            SELECT * FROM post_comments WHERE id = {commentId} AND deleted_at IS NULL FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);
        if (comment is null)
            return ModerationResult.NotFound;
        if (areaScoped && (comment.AuthorId == adminId ||
            await HasReportedAsync(adminId, null, comment.Id, cancellationToken)))
        {
            return ModerationResult.Forbidden;
        }

        var state = NextState(comment.ModerationStatus, decision);
        if (state is null || (decision == ModerationDecision.Approve &&
            !await CommunityQueries.PublishedPosts(dbContext).AnyAsync(post => post.Id == comment.PostId, cancellationToken)))
        {
            return ModerationResult.Conflict;
        }

        comment.ModerationStatus = state;
        comment.PublishedAt = PublicationTime(state);
        await SaveDecisionAsync(adminId, null, comment.Id, decision, reason, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ModerationResult.Applied;
    }

    public Task<CommunityPage<ModerationReportItem>> GetReportsAsync(
        long? postId, long? commentId, int page, int pageSize, CancellationToken cancellationToken,
        long? moderatorId = null)
    {
        var pending = dbContext.ContentReports.AsNoTracking().Where(report => report.Status == CommunityRules.Pending);
        if (moderatorId.HasValue)
        {
            var areas = scope.AreaIds(moderatorId);
            pending = pending.Where(report => areas.Contains(
                report.PostId != null ? report.Post!.AreaId : report.Comment!.Post.AreaId));
        }

        var ranked = pending.Where(report => (postId == null || report.PostId == postId) &&
                (commentId == null || report.CommentId == commentId))
            .Select(report => new
            {
                Report = report,
                PendingReporterCount = pending.Where(other =>
                        other.PostId == report.PostId && other.CommentId == report.CommentId)
                    .Select(other => other.ReporterId).Distinct().Count()
            })
            .OrderByDescending(item => item.PendingReporterCount).ThenBy(item => item.Report.Id);

        return ranked.Select(item => new ModerationReportItem(
                item.Report.Id, item.Report.ReporterId, item.Report.PostId, item.Report.CommentId,
                item.Report.PostId ?? item.Report.Comment!.PostId,
                item.Report.PostId != null ? item.Report.Post!.Content : item.Report.Comment!.Content,
                item.Report.PostId != null ? item.Report.Post!.ModerationStatus : item.Report.Comment!.ModerationStatus,
                item.Report.PostId != null ? item.Report.Post!.DeletedAt != null :
                    item.Report.Comment!.DeletedAt != null || item.Report.Comment.Post.DeletedAt != null,
                item.Report.Reason, item.PendingReporterCount))
            .PageAsync(page, pageSize, cancellationToken);
    }

    public Task<CommunityPage<ModerationReportHistoryItem>> GetReportHistoryAsync(
        long? reportId, long? postId, long? commentId, string? resolution, int page, int pageSize,
        CancellationToken cancellationToken) =>
        dbContext.ContentReports.AsNoTracking()
            .Where(report => (report.Status == CommunityRules.ReportResolved ||
                report.Status == CommunityRules.ReportDismissed) &&
                (reportId == null || report.Id == reportId) &&
                (postId == null || report.PostId == postId) &&
                (commentId == null || report.CommentId == commentId) &&
                (resolution == null || report.Status == resolution))
            .OrderByDescending(report => report.ResolvedAt.HasValue)
            .ThenByDescending(report => report.ResolvedAt).ThenByDescending(report => report.Id)
            .Select(report => new ModerationReportHistoryItem(
                report.Id, report.ReporterId, report.PostId, report.CommentId,
                report.PostId ?? report.Comment!.PostId, report.Reason, report.Status,
                report.ResolutionReason, report.ResolvedById, report.ResolvedAt))
            .PageAsync(page, pageSize, cancellationToken);

    public async Task<ModerationResult> ResolveReportAsync(
        long adminId, long id, string resolution, string reason, CancellationToken cancellationToken,
        bool areaScoped = false)
    {
        if (!areaScoped)
            return await SaveReportResolutionAsync(adminId, id, resolution, reason, cancellationToken);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var target = await dbContext.ContentReports.AsNoTracking().Where(report => report.Id == id)
            .Select(report => new
            {
                ParentPostId = report.PostId ?? report.Comment!.PostId,
                TargetAuthorId = report.PostId != null ? report.Post!.AuthorId : report.Comment!.AuthorId,
                report.PostId,
                report.CommentId
            }).SingleOrDefaultAsync(cancellationToken);
        if (target is null)
            return ModerationResult.NotFound;

        var post = await LockPostAsync(target.ParentPostId, cancellationToken);
        if (post is null || !await scope.CanModerateAsync(adminId, post.AreaId, cancellationToken))
            return ModerationResult.NotFound;
        if (target.TargetAuthorId == adminId ||
            await HasReportedAsync(adminId, target.PostId, target.CommentId, cancellationToken))
        {
            return ModerationResult.Forbidden;
        }

        var result = await SaveReportResolutionAsync(adminId, id, resolution, reason, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private Task<bool> HasReportedAsync(long moderatorId, long? postId, long? commentId,
        CancellationToken cancellationToken) =>
        dbContext.ContentReports.AnyAsync(report => report.ReporterId == moderatorId &&
            report.PostId == postId && report.CommentId == commentId, cancellationToken);

    private Task<CommunityPost?> LockPostAsync(long postId, CancellationToken cancellationToken) =>
        dbContext.CommunityPosts.FromSqlInterpolated($"""
            SELECT * FROM community_posts WHERE id = {postId} FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);

    private async Task<ModerationResult> SaveReportResolutionAsync(
        long adminId, long id, string resolution, string reason, CancellationToken cancellationToken)
    {
        var resolvedAt = DateTimeOffset.UtcNow;
        var changed = await dbContext.ContentReports.Where(report => report.Id == id &&
                report.Status == CommunityRules.Pending)
            .ExecuteUpdateAsync(updates => updates.SetProperty(report => report.Status, resolution)
                .SetProperty(report => report.ResolvedById, adminId)
                .SetProperty(report => report.ResolvedAt, resolvedAt)
                .SetProperty(report => report.ResolutionReason, reason), cancellationToken);
        if (changed == 1)
        {
            return ModerationResult.Applied;
        }
        return await dbContext.ContentReports.AnyAsync(report => report.Id == id, cancellationToken)
            ? ModerationResult.Conflict
            : ModerationResult.NotFound;
    }

    private IQueryable<ModerationQueueItem> PendingPosts(IQueryable<long>? areas, bool unassigned)
    {
        var posts = dbContext.CommunityPosts.AsNoTracking()
            .Where(post => post.DeletedAt == null && post.ModerationStatus == CommunityRules.Pending);
        if (areas is not null)
            posts = posts.Where(post => areas.Contains(post.AreaId) != unassigned);

        return posts.OrderBy(post => post.Id)
            .Select(post => new ModerationQueueItem("POST", post.Id, null, post.AreaId,
                new CommunityAuthor(post.AuthorId, post.Author.DisplayName), post.Title, post.Content,
                post.Media.OrderBy(media => media.SortOrder).ThenBy(media => media.Id)
                    .Select(media => new CommunityMedia(media.Id, media.MediaType, media.SortOrder)).ToList()));
    }

    private IQueryable<ModerationQueueItem> PendingComments(IQueryable<long>? areas, bool unassigned)
    {
        var comments = dbContext.PostComments.AsNoTracking()
            .Where(comment => comment.DeletedAt == null && comment.ModerationStatus == CommunityRules.Pending &&
                CommunityQueries.PublishedPosts(dbContext).Any(post => post.Id == comment.PostId));
        if (areas is not null)
            comments = comments.Where(comment => areas.Contains(comment.Post.AreaId) != unassigned);

        return comments.OrderBy(comment => comment.CreatedAt).ThenBy(comment => comment.Id)
            .Select(comment => new ModerationQueueItem("COMMENT", comment.Id, comment.PostId, comment.Post.AreaId,
                new CommunityAuthor(comment.AuthorId, comment.Author.DisplayName), null, comment.Content,
                Array.Empty<CommunityMedia>()));
    }

    private async Task SaveDecisionAsync(long adminId, long? postId, long? commentId,
        ModerationDecision decision, string? reason, CancellationToken cancellationToken)
    {
        dbContext.ModerationActions.Add(new ModerationAction
        {
            AdminId = adminId,
            PostId = postId,
            CommentId = commentId,
            Action = decision switch
            {
                ModerationDecision.Approve => "APPROVE",
                ModerationDecision.Reject => CommunityRules.RejectionAction,
                _ => CommunityRules.HideAction
            },
            Reason = reason
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string? NextState(string current, ModerationDecision decision) => (current, decision) switch
    {
        (CommunityRules.Pending, ModerationDecision.Approve) => CommunityRules.Approved,
        (CommunityRules.Pending, ModerationDecision.Reject) => CommunityRules.Rejected,
        (CommunityRules.Approved, ModerationDecision.Hide) => CommunityRules.Hidden,
        _ => null
    };

    private static DateTimeOffset? PublicationTime(string state) =>
        state == CommunityRules.Approved ? DateTimeOffset.UtcNow : null;
}
