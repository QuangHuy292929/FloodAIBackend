using FloodAI.Business.Forecasting;
using FloodAI.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace FloodAI.Business.Follows;

public sealed record ForecastFollow(string TargetType, string TargetCode, string? DisplayName, bool Available,
    DateTimeOffset FollowedAt);

public sealed class ForecastFollowService(FloodAiDbContext db, ForecastLocationRegistry registry)
{
    public const string Basin = "BASIN";
    public const string Location = "FORECAST_LOCATION";

    public async Task<IReadOnlyList<ForecastFollow>> GetAsync(long userId, CancellationToken cancellationToken)
    {
        var items = await db.UserForecastFollows.AsNoTracking().Where(item => item.UserId == userId)
            .OrderByDescending(item => item.CreatedAt).ThenBy(item => item.TargetType).ThenBy(item => item.TargetCode)
            .ToListAsync(cancellationToken);
        return items.Select(item =>
        {
            var target = Resolve(item.TargetType, item.TargetCode);
            return new ForecastFollow(item.TargetType, item.TargetCode, target.Name, target.Available, item.CreatedAt);
        }).ToArray();
    }

    public async Task<bool> FollowAsync(long userId, string targetType, string targetCode, CancellationToken cancellationToken)
    {
        if (Resolve(targetType, targetCode).Name is null)
            return false;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_forecast_follows (user_id, target_type, target_code)
            VALUES ({userId}, {targetType}, {targetCode})
            ON CONFLICT (user_id, target_type, target_code) DO NOTHING
            """, cancellationToken);
        return true;
    }

    public Task UnfollowAsync(long userId, string targetType, string targetCode, CancellationToken cancellationToken) =>
        db.UserForecastFollows.Where(item => item.UserId == userId && item.TargetType == targetType && item.TargetCode == targetCode)
            .ExecuteDeleteAsync(cancellationToken);

    private (string? Name, bool Available) Resolve(string targetType, string targetCode) => targetType switch
    {
        Basin when registry.FindBasin(targetCode) is { } basin =>
            (basin.Name, registry.Locations.Any(item => item.BasinCode == basin.Code && item.SupportsDirectFlow)),
        Location when registry.FindLocation(targetCode) is { } location =>
            (location.Name, location.SupportsDirectFlow),
        _ => (null, false)
    };
}
