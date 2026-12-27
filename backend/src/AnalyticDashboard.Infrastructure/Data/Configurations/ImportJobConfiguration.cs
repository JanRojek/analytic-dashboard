using AnalyticDashboard.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AnalyticDashboard.Infrastructure.Data.Serialization;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class ImportJobConfiguration
    : IEntityTypeConfiguration<ImportJob>
{
    public void Configure(EntityTypeBuilder<ImportJob> builder)
    {
        builder.ToTable("import_jobs", table =>
        {
            table.HasCheckConstraint(
                "CK_import_jobs_RequiresValidatedArtifact",
                "NOT \"RequiresValidatedArtifact\" OR (\"SourceFormat\" IN ('Csv', 'Tsv') AND \"Plan\" IS NOT NULL)"
            );
        });

        builder.HasKey(job => job.Id);
        builder.Property(job => job.RequiresValidatedArtifact).HasDefaultValue(false);

        builder.Property(job => job.SourceFormat)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(job => job.DatasetVersionId)
            .IsRequired();

        builder.Property(job => job.SourceFileName)
            .IsRequired()
            .HasMaxLength(DatasetVersion.MaxOriginalFileNameLength);

        builder.Property(job => job.SourceStorageKey)
            .IsRequired()
            .HasMaxLength(500);

        builder.Property(job => job.Plan)
            .HasConversion(
                plan => ImportJsonSerializer.SerializePlan(plan!),
                json => ImportJsonSerializer.DeserializePlan(json)
            )
            .HasColumnType("jsonb");

        builder.Property(job => job.Status)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(job => job.ErrorMessage)
            .HasMaxLength(2000);

        builder.Property(job => job.AttemptNumber)
            .HasDefaultValue(0L);

        builder.Property(job => job.CreatedAtUtc)
            .IsRequired();

        builder.Property(job => job.StartedAtUtc);

        builder.Property(job => job.LeaseExpiresAtUtc);

        builder.Property(job => job.CompletedAtUtc);

        builder
            .HasOne<DatasetVersion>()
            .WithMany()
            .HasForeignKey(job => job.DatasetVersionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasIndex(job => job.DatasetVersionId)
            .IsUnique();

        builder.HasIndex(job => new
            {
                job.LeaseExpiresAtUtc,
                job.Id
            })
            .HasFilter("\"Status\" = 'Running'");

        builder
            .HasIndex(job => new
            {
                job.Status,
                job.CreatedAtUtc,
                job.Id
            });
    }
}
