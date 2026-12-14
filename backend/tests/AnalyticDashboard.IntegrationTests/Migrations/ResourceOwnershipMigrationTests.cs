using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace AnalyticDashboard.IntegrationTests.Migrations;

public sealed class ResourceOwnershipMigrationTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _fixture;

    public ResourceOwnershipMigrationTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Migration_ShouldPreserveResourcesAndOwners_WhenRemovingProjects()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new CustomWebApplicationFactory(_fixture.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261130210610_AddCsvImportPlan", cancellationToken);

        var ownerId = Guid.NewGuid();
        var otherOwnerId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var otherProjectId = Guid.NewGuid();
        var datasetId = Guid.NewGuid();
        var dashboardId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var reservedDatasetId = Guid.NewGuid();
        var reservedVersionId = Guid.NewGuid();
        var sourceKey = $"datasets/{reservedDatasetId:N}/imports/{reservedVersionId:N}/source.csv";

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO projects ("Id", "OwnerId", "Name", "CreatedAtUtc")
            VALUES ({projectId}, {ownerId}, 'First project', now()),
                   ({otherProjectId}, {otherOwnerId}, 'Second project', now());

            INSERT INTO datasets ("Id", "ProjectId", "Name", "CreatedAtUtc")
            VALUES ({datasetId}, {otherProjectId}, 'Existing dataset', now());

            INSERT INTO "Dashboards" ("Id", "ProjectId", "Name", "Revision", "CreatedAtUtc")
            VALUES ({dashboardId}, {projectId}, 'Existing dashboard', 0, now());

            INSERT INTO import_sessions (
                "Id", "ProjectId", "DatasetId", "DatasetVersionId",
                "OriginalFileName", "FileSizeBytes", "SourceStorageKey", "Status",
                "Revision", "CreatedAtUtc", "ExpiresAtUtc"
            )
            VALUES (
                {sessionId}, {projectId}, {reservedDatasetId}, {reservedVersionId},
                'source.csv', 12, {sourceKey}, 'Uploading', 0, now(), now() + interval '1 hour'
            );
            """, cancellationToken);

        await migrator.MigrateAsync("20261204191702_AddDirectResourceOwnership", cancellationToken);

        var migratedDatasetOwner = await context.Datasets
            .Where(dataset => dataset.Id == datasetId)
            .Select(dataset => dataset.OwnerId)
            .SingleAsync(cancellationToken);
        Assert.Equal(otherOwnerId, migratedDatasetOwner);
        var migratedDashboardOwner = await context.Dashboards
            .Where(dashboard => dashboard.Id == dashboardId)
            .Select(dashboard => dashboard.OwnerId)
            .SingleAsync(cancellationToken);
        Assert.Equal(ownerId, migratedDashboardOwner);
        var migratedSessionOwner = await context.ImportSessions
            .Where(session => session.Id == sessionId)
            .Select(session => session.OwnerId)
            .SingleAsync(cancellationToken);

        Assert.Equal(ownerId, migratedSessionOwner);

        (FormattableString Sql, string Constraint)[] mismatches =
        [
            (
                $"UPDATE datasets SET \"OwnerId\" = {ownerId} WHERE \"Id\" = {datasetId}",
                "FK_datasets_projects_ProjectId"
            ),
            (
                $"UPDATE \"Dashboards\" SET \"OwnerId\" = {otherOwnerId} WHERE \"Id\" = {dashboardId}",
                "FK_Dashboards_projects_ProjectId"
            ),
            (
                $"UPDATE import_sessions SET \"OwnerId\" = {otherOwnerId} WHERE \"Id\" = {sessionId}",
                "FK_import_sessions_projects_ProjectId"
            )
        ];

        foreach (var (sql, constraint) in mismatches)
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(
                () => context.Database.ExecuteSqlInterpolatedAsync(sql, cancellationToken)
            );
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
            Assert.Equal(constraint, exception.ConstraintName);
        }

        await context.Database.MigrateAsync(cancellationToken);
        context.ChangeTracker.Clear();

        var dataset = await context.Datasets.SingleAsync(item => item.Id == datasetId, cancellationToken);
        var dashboard = await context.Dashboards.SingleAsync(item => item.Id == dashboardId, cancellationToken);
        var session = await context.ImportSessions.SingleAsync(item => item.Id == sessionId, cancellationToken);

        Assert.Equal(otherOwnerId, dataset.OwnerId);
        Assert.Equal(ownerId, dashboard.OwnerId);
        Assert.Equal(ownerId, session.OwnerId);
        Assert.Equal("Existing dataset", dataset.Name);
        Assert.Equal(dataset.CreatedAtUtc, dataset.LastUpdatedAtUtc);
        Assert.Equal("Existing dashboard", dashboard.Name);
        Assert.Null(dashboard.LastUpdatedAtUtc);
        Assert.Equal(reservedDatasetId, session.DatasetId);
        Assert.Equal(reservedVersionId, session.DatasetVersionId);
        Assert.Equal(sourceKey, session.SourceStorageKey);
        Assert.Equal(ImportSourceFormat.Csv, session.SourceFormat);

        var projectTableRemoved = await context.Database.SqlQuery<bool>($"""
            SELECT to_regclass('projects') IS NULL AS "Value"
            """).ToListAsync(cancellationToken);
        Assert.True(Assert.Single(projectTableRemoved));
    }
}
