using AnalyticDashboard.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class DatasetConfiguration
    : IEntityTypeConfiguration<Dataset>
{
    public void Configure(
        EntityTypeBuilder<Dataset> builder)
    {
        builder.ToTable("datasets", table => table.HasCheckConstraint(
            "CK_datasets_OwnerId_NotEmpty",
            "\"OwnerId\" <> '00000000-0000-0000-0000-000000000000'::uuid"
        ));

        builder.HasKey(dataset => dataset.Id);

        builder.Property(dataset => dataset.OwnerId)
            .IsRequired();

        builder.Property(dataset => dataset.CurrentVersionId);

        builder.Property(dataset => dataset.Name)
            .IsRequired()
            .HasMaxLength(Dataset.MaxNameLength);

        builder.Property(dataset => dataset.CreatedAtUtc)
            .IsRequired();

        builder
            .HasOne<DatasetVersion>()
            .WithMany()
            .HasForeignKey(dataset => dataset.CurrentVersionId)
            .OnDelete(DeleteBehavior.NoAction);

        builder
            .HasIndex(dataset => new
            {
                dataset.OwnerId,
                dataset.CreatedAtUtc,
                dataset.Id
            })
            .IsDescending(
                false,
                true,
                false
            );
    }
}
