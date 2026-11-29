using FloodAI.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FloodAI.DataAccess.Configurations;

internal sealed class ForecastRegistryDocumentConfiguration : IEntityTypeConfiguration<ForecastRegistryDocument>
{
    public void Configure(EntityTypeBuilder<ForecastRegistryDocument> builder)
    {
        builder.ToTable("forecast_registry_documents", table => table.HasCheckConstraint(
            "ck_forecast_registry_documents_key", "registry_key = 'public'"));
        builder.HasKey(document => document.Key);
        builder.Property(document => document.Key).HasColumnName("registry_key").HasMaxLength(16);
        builder.Property(document => document.Document).HasColumnName("document").HasColumnType("jsonb");
        builder.Property(document => document.PublishedAt).HasColumnName("published_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
    }
}
