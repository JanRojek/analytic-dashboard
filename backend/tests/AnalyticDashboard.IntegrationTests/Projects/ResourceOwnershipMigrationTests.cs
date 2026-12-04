using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace AnalyticDashboard.IntegrationTests.Projects;

public sealed class ResourceOwnershipMigrationTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _fixture;

    public ResourceOwnershipMigrationTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Migration_ShouldBackfillResourceOwners_AndRejectMismatchedProjectOwnership()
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

        await context.Database.MigrateAsync(cancellationToken);

        Assert.Equal(otherOwnerId, (await context.Datasets.SingleAsync(
            dataset => dataset.Id == datasetId,
            cancellationToken
        )).OwnerId);
        Assert.Equal(ownerId, (await context.Dashboards.SingleAsync(
            dashboard => dashboard.Id == dashboardId,
            cancellationToken
        )).OwnerId);
        Assert.Equal(ownerId, (await context.ImportSessions.SingleAsync(
            session => session.Id == sessionId,
            cancellationToken
        )).OwnerId);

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
    }
}
