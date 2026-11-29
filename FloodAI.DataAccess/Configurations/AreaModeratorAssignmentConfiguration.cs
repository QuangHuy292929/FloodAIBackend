using FloodAI.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FloodAI.DataAccess.Configurations;

internal sealed class AreaModeratorAssignmentConfiguration : IEntityTypeConfiguration<AreaModeratorAssignment>
{
    public void Configure(EntityTypeBuilder<AreaModeratorAssignment> builder)
    {
        builder.ToTable("area_moderator_assignments", table => table.HasCheckConstraint(
            "ck_area_moderator_assignments_revocation",
            "(revoked_at IS NULL AND revoked_by_id IS NULL) OR (revoked_at >= assigned_at AND revoked_at IS NOT NULL AND revoked_by_id IS NOT NULL)"));

        builder.HasKey(assignment => assignment.Id);
        builder.Property(assignment => assignment.Id).HasColumnName("id");
        builder.Property(assignment => assignment.UserId).HasColumnName("user_id");
        builder.Property(assignment => assignment.AreaId).HasColumnName("area_id");
        builder.Property(assignment => assignment.AssignedById).HasColumnName("assigned_by_id");
        builder.Property(assignment => assignment.AssignedAt).HasColumnName("assigned_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        builder.Property(assignment => assignment.RevokedById).HasColumnName("revoked_by_id");
        builder.Property(assignment => assignment.RevokedAt).HasColumnName("revoked_at");

        builder.HasIndex(assignment => new { assignment.UserId, assignment.AreaId })
            .IsUnique().HasFilter("revoked_at IS NULL")
            .HasDatabaseName("ux_area_moderator_assignments_active");
        builder.HasOne(assignment => assignment.User).WithMany().HasForeignKey(assignment => assignment.UserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Area>().WithMany().HasForeignKey(assignment => assignment.AreaId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(assignment => assignment.AssignedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(assignment => assignment.RevokedById)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
