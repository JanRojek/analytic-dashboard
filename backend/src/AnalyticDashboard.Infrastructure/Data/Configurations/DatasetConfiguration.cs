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
        builder.ToTable("datasets");

        builder.HasKey(dataset => dataset.Id);

        builder.Property(dataset => dataset.ProjectId)
            .IsRequired();

        builder.Property(dataset => dataset.OwnerId)
            .IsRequired();

        builder.Property(dataset => dataset.CurrentVersionId);

        builder.Property(dataset => dataset.Name)
            .IsRequired()
            .HasMaxLength(Dataset.MaxNameLength);

        builder.Property(dataset => dataset.CreatedAtUtc)
            .IsRequired();

        builder
            .HasOne<Project>()
            .WithMany()
            .HasForeignKey(dataset => new { dataset.OwnerId, dataset.ProjectId })
            .HasPrincipalKey(project => new { project.OwnerId, project.Id })
            .HasConstraintName("FK_datasets_projects_ProjectId")
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasOne<DatasetVersion>()
            .WithMany()
            .HasForeignKey(dataset => dataset.CurrentVersionId)
            .OnDelete(DeleteBehavior.NoAction);

        builder
            .HasIndex(dataset => new
            {
                dataset.ProjectId,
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
