namespace FloodAI.DataAccess.Entities;

public sealed class AreaModeratorAssignment
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public long AreaId { get; set; }
    public long AssignedById { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public long? RevokedById { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public User User { get; set; } = null!;
}
