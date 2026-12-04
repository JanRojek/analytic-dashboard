using System.Text.Json;

using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class ImportSessionConfiguration : IEntityTypeConfiguration<ImportSession>
{
    public void Configure(EntityTypeBuilder<ImportSession> builder)
    {
        builder.ToTable("import_sessions", table =>
        {
            table.HasCheckConstraint(
                "CK_import_sessions_FileSizeBytes_Positive",
                "\"FileSizeBytes\" > 0"
            );
            table.HasCheckConstraint(
                "CK_import_sessions_ExpiresAtUtc_AfterCreation",
                "\"ExpiresAtUtc\" > \"CreatedAtUtc\""
            );
            table.HasCheckConstraint(
                "CK_import_sessions_Revision_NonNegative",
                "\"Revision\" >= 0"
            );
            table.HasCheckConstraint(
                "CK_import_sessions_ConfirmedJob",
                "(\"Status\" = 'Confirmed') = (\"ConfirmedImportJobId\" IS NOT NULL)"
            );
        });

        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();

        builder.Property(session => session.OwnerId)
            .IsRequired();

        builder.Property(session => session.OriginalFileName)
            .IsRequired()
            .HasMaxLength(DatasetVersion.MaxOriginalFileNameLength);

        builder.Property(session => session.SourceStorageKey)
            .IsRequired()
            .HasMaxLength(500);

        builder.Property(session => session.Plan)
            .HasConversion(
                plan => JsonSerializer.Serialize(plan, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<CsvImportPlan>(json, (JsonSerializerOptions?)null)!
            )
            .HasColumnType("jsonb");

        builder.Property(session => session.Status)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(session => session.Revision)
            .IsConcurrencyToken();

        builder.Property(session => session.Configuration)
            .HasConversion(
                configuration => JsonSerializer.Serialize(configuration, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<CsvImportConfiguration>(json, (JsonSerializerOptions?)null)!
            )
            .HasColumnType("jsonb");

        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(session => new { session.OwnerId, session.ProjectId })
            .HasPrincipalKey(project => new { project.OwnerId, project.Id })
            .HasConstraintName("FK_import_sessions_projects_ProjectId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(session => session.DatasetId).IsUnique();
        builder.HasIndex(session => session.DatasetVersionId).IsUnique();
        builder.HasIndex(session => new { session.Status, session.ExpiresAtUtc });
        builder.HasIndex(session => new { session.ProjectId, session.Status });
        builder.HasIndex(session => new { session.OwnerId, session.ExpiresAtUtc })
            .HasFilter("\"Status\" <> 'Confirmed'");
    }
}
