using System.Text.Json;

using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class ImportJobConfiguration
    : IEntityTypeConfiguration<ImportJob>
{
    public void Configure(EntityTypeBuilder<ImportJob> builder)
    {
        builder.ToTable("import_jobs");

        builder.HasKey(job => job.Id);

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
                plan => JsonSerializer.Serialize(plan, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<CsvImportPlan>(json, (JsonSerializerOptions?)null)!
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
