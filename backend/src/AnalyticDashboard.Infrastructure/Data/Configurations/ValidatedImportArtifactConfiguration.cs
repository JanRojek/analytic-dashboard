using AnalyticDashboard.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class ValidatedImportArtifactConfiguration : IEntityTypeConfiguration<ValidatedImportArtifact>
{
    public void Configure(EntityTypeBuilder<ValidatedImportArtifact> builder)
    {
        builder.ToTable("validated_import_artifacts", table =>
        {
            table.HasCheckConstraint("CK_validated_artifacts_Identity", """
                "Id" <> '00000000-0000-0000-0000-000000000000' AND
                "OwnerId" <> '00000000-0000-0000-0000-000000000000' AND
                "SessionId" <> '00000000-0000-0000-0000-000000000000' AND
                "DatasetId" <> '00000000-0000-0000-0000-000000000000' AND
                "DatasetVersionId" <> '00000000-0000-0000-0000-000000000000' AND
                "ValidatedRevision" > 0 AND "SourceFormat" IN ('Csv', 'Tsv')
                """);
            table.HasCheckConstraint("CK_validated_artifacts_Keys", """
                "StorageKey" = 'datasets/' || replace("DatasetId"::text, '-', '') ||
                    '/versions/' || replace("DatasetVersionId"::text, '-', '') ||
                    '/validated/' || replace("Id"::text, '-', '') || '.parquet' AND
                "SourceStorageKey" = 'datasets/' || replace("DatasetId"::text, '-', '') ||
                    '/imports/' || replace("DatasetVersionId"::text, '-', '') ||
                    '/source.' || lower("SourceFormat")
                """);
            table.HasCheckConstraint("CK_validated_artifacts_Reservation", """
                "SizeBytes" > 0 AND "CreatedAtUtc" < "ReservationExpiresAtUtc" AND
                "PlanFingerprintVersion" > 0 AND length("ConverterVersion") > 0
                """);
            table.HasCheckConstraint("CK_validated_artifacts_State", """
                "State" IN ('Reserved', 'Ready', 'Assigned', 'Published', 'Retired') AND
                ("State" NOT IN ('Assigned', 'Published') OR "JobId" IS NOT NULL) AND
                ("State" NOT IN ('Reserved', 'Ready') OR "JobId" IS NULL)
                """);
            table.HasCheckConstraint("CK_validated_artifacts_Evidence", """
                ("State" IN ('Reserved', 'Retired') AND "JobId" IS NULL AND
                    "PlanFingerprint" IS NULL AND "PreparedContentSha256" IS NULL AND "ParquetSha256" IS NULL)
                OR
                ("State" <> 'Reserved' AND "PlanFingerprint" IS NOT NULL AND
                    "PreparedContentSha256" IS NOT NULL AND "ParquetSha256" IS NOT NULL AND
                    "PlanFingerprint" ~ '^[0-9A-F]{64}$' AND
                    "PreparedContentSha256" ~ '^[0-9A-F]{64}$' AND
                    "ParquetSha256" ~ '^[0-9A-F]{64}$')
                """);
        });

        builder.HasKey(artifact => artifact.Id);
        builder.Property(artifact => artifact.Id).ValueGeneratedNever();
        builder.Property(artifact => artifact.SourceFormat).HasConversion<string>().HasMaxLength(20);
        builder.Property(artifact => artifact.State).HasConversion<string>().HasMaxLength(20).IsConcurrencyToken();
        builder.Property(artifact => artifact.SourceStorageKey).HasMaxLength(500);
        builder.Property(artifact => artifact.StorageKey).HasMaxLength(500);
        builder.Property(artifact => artifact.ConverterVersion).HasMaxLength(64);
        builder.Property(artifact => artifact.PlanFingerprint).HasMaxLength(64);
        builder.Property(artifact => artifact.PreparedContentSha256).HasMaxLength(64);
        builder.Property(artifact => artifact.ParquetSha256).HasMaxLength(64);

        // SessionId records provenance. Confirmed sessions may expire while their jobs still run.
        builder.HasOne<ImportJob>()
            .WithOne()
            .HasForeignKey<ValidatedImportArtifact>(artifact => artifact.JobId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(artifact => artifact.StorageKey).IsUnique();
        builder.HasIndex(artifact => artifact.SessionId)
            .IsUnique()
            .HasFilter("\"State\" IN ('Ready', 'Assigned', 'Published')");
        builder.HasIndex(artifact => new { artifact.SessionId, artifact.ValidatedRevision });
        builder.HasIndex(artifact => new { artifact.OwnerId, artifact.State });
        builder.HasIndex(artifact => new { artifact.State, artifact.ReservationExpiresAtUtc });
    }
}
