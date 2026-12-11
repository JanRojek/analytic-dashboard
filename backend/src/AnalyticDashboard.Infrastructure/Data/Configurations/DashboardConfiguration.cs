using AnalyticDashboard.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnalyticDashboard.Infrastructure.Data.Configurations;

public sealed class DashboardConfiguration : IEntityTypeConfiguration<Dashboard>
{
    public void Configure(EntityTypeBuilder<Dashboard> builder)
    {
        builder.ToTable("Dashboards", table => table.HasCheckConstraint(
            "CK_Dashboards_OwnerId_NotEmpty",
            "\"OwnerId\" <> '00000000-0000-0000-0000-000000000000'::uuid"
        ));

        builder.HasKey(dashboard => dashboard.Id);

        builder.Property(dashboard => dashboard.OwnerId)
            .IsRequired();

        builder.Property(dashboard => dashboard.Name)
            .IsRequired()
            .HasMaxLength(Dashboard.MaxNameLength);

        builder.Property(dashboard => dashboard.CreatedAtUtc)
            .IsRequired();

        builder.Property(dashboard => dashboard.LastUpdatedAtUtc);
        builder.Property(dashboard => dashboard.ThumbnailSha256)
            .HasMaxLength(64);

        builder.HasIndex(dashboard => new
            {
                dashboard.OwnerId,
                dashboard.CreatedAtUtc,
                dashboard.Id
            })
            .IsDescending(false, true, false);

        builder.Property(dashboard => dashboard.Revision)
            .IsRequired()
            .IsConcurrencyToken();
    }
}
