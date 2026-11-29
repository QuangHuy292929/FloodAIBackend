using FloodAI.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FloodAI.DataAccess.Configurations;

internal sealed class UserForecastFollowConfiguration : IEntityTypeConfiguration<UserForecastFollow>
{
    public void Configure(EntityTypeBuilder<UserForecastFollow> builder)
    {
        builder.ToTable("user_forecast_follows", table =>
        {
            table.HasCheckConstraint("ck_user_forecast_follows_type", "target_type IN ('BASIN', 'FORECAST_LOCATION')");
            table.HasCheckConstraint("ck_user_forecast_follows_code", "target_code ~ '^[a-z0-9]+(_[a-z0-9]+)*$'");
        });
        builder.HasKey(follow => new { follow.UserId, follow.TargetType, follow.TargetCode });
        builder.Property(follow => follow.UserId).HasColumnName("user_id");
        builder.Property(follow => follow.TargetType).HasColumnName("target_type").HasMaxLength(17);
        builder.Property(follow => follow.TargetCode).HasColumnName("target_code").HasMaxLength(64);
        builder.Property(follow => follow.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
        builder.HasOne<User>().WithMany().HasForeignKey(follow => follow.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
