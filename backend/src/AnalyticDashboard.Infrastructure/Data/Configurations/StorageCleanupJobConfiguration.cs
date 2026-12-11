using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class StorageCleanupJobConfiguration
    : IEntityTypeConfiguration<StorageCleanupJob>
{
    public void Configure(EntityTypeBuilder<StorageCleanupJob> builder)
    {
        builder.ToTable("storage_cleanup_jobs", table => table.HasCheckConstraint(
            "CK_StorageCleanupJobs_Target",
            """("DatasetId" IS NOT NULL AND "DashboardId" IS NULL AND "OwnerId" IS NULL AND "ThumbnailPublicationId" IS NULL) OR ("DatasetId" IS NULL AND "DashboardId" IS NOT NULL AND "OwnerId" IS NOT NULL AND "ThumbnailPublicationId" IS NOT NULL)"""
        ));

        builder.HasKey(job => job.Id);

        builder.Property(job => job.Id)
            .ValueGeneratedNever();

        builder.HasIndex(job => job.DatasetId)
            .IsUnique();

        builder.HasIndex(job => job.NextAttemptAtUtc);
    }
}
