namespace FloodAI.DataAccess.Entities;

public sealed class UserForecastFollow
{
    public long UserId { get; set; }
    public required string TargetType { get; set; }
    public required string TargetCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
