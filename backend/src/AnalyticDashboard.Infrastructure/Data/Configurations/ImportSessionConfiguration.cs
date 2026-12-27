using AnalyticDashboard.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AnalyticDashboard.Infrastructure.Data.Serialization;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class ImportSessionConfiguration : IEntityTypeConfiguration<ImportSession>
{
    public void Configure(EntityTypeBuilder<ImportSession> builder)
    {
        builder.ToTable("import_sessions", table =>
        {
            table.HasCheckConstraint(
                "CK_import_sessions_OwnerId_NotEmpty",
                "\"OwnerId\" <> '00000000-0000-0000-0000-000000000000'::uuid"
            );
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
            table.HasCheckConstraint(
                "CK_import_sessions_RequiresValidatedArtifact",
                "NOT \"RequiresValidatedArtifact\" OR (\"Status\" = 'Ready' AND \"SourceFormat\" IN ('Csv', 'Tsv') AND \"Plan\" IS NOT NULL)"
            );
        });

        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();

        builder.Property(session => session.OwnerId)
            .IsRequired();

        builder.Property(session => session.SourceFormat)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(session => session.OriginalFileName)
            .IsRequired()
            .HasMaxLength(DatasetVersion.MaxOriginalFileNameLength);

        builder.Property(session => session.SourceStorageKey)
            .IsRequired()
            .HasMaxLength(500);

        builder.Property(session => session.Plan)
            .HasConversion(
                plan => ImportJsonSerializer.SerializePlan(plan!),
                json => ImportJsonSerializer.DeserializePlan(json)
            )
            .HasColumnType("jsonb");

        builder.Property(session => session.Status)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(session => session.Revision)
            .IsConcurrencyToken();

        builder.Property(session => session.RequiresValidatedArtifact).HasDefaultValue(false);

        builder.Property(session => session.Configuration)
            .HasConversion(
                configuration => ImportJsonSerializer.SerializeConfiguration(configuration!),
                json => ImportJsonSerializer.DeserializeConfiguration(json)
            )
            .HasColumnType("jsonb");

        builder.HasIndex(session => session.DatasetId).IsUnique();
        builder.HasIndex(session => session.DatasetVersionId).IsUnique();
        builder.HasIndex(session => new { session.Status, session.ExpiresAtUtc });
        builder.HasIndex(session => new { session.OwnerId, session.ExpiresAtUtc })
            .HasFilter("\"Status\" <> 'Confirmed'");
    }
}
