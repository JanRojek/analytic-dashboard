using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportSessionRepositoryTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public ImportSessionRepositoryTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Session_ShouldPersistConfigurationAndEnforceOwnershipAndConcurrency()
    {
        var ownerId = Guid.NewGuid();
        var resourceOwnerId = ownerId;
        var now = DateTime.UtcNow;
        var session = new ImportSession(
            resourceOwnerId,
            ImportSourceFormat.Csv,
            "sales.csv",
            100L,
            now,
            TimeSpan.FromHours(24)
        );
        var configuration = new DelimitedTextImportConfiguration(
            ';',
            CsvFileEncoding.Windows1250,
            true,
            '"',
            '"',
            true
        );
        session.MarkReady(now);
        session.SetConfiguration(configuration, now);

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var setupContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var repository = scope.ServiceProvider.GetRequiredService<IImportSessionRepository>();
            repository.Add(session);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken);
        }

        await using var firstScope = _fixture.Services.CreateAsyncScope();
        await using var secondScope = _fixture.Services.CreateAsyncScope();
        var firstRepository = firstScope.ServiceProvider.GetRequiredService<IImportSessionRepository>();
        var secondRepository = secondScope.ServiceProvider.GetRequiredService<IImportSessionRepository>();

        Assert.Null(await firstRepository.GetByIdAndOwnerAsync(
            session.Id,
            Guid.NewGuid(),
            CancellationToken)
        );
        Assert.Null(await firstRepository.GetByIdAndOwnerAsync(
            Guid.NewGuid(),
            ownerId,
            CancellationToken)
        );

        var first = await firstRepository.GetByIdAndOwnerAsync(
            session.Id,
            ownerId,
            CancellationToken
        );
        var second = await secondRepository.GetByIdAndOwnerAsync(
            session.Id,
            ownerId,
            CancellationToken
        );
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(configuration, first.Configuration);
        Assert.Equal(ImportSourceFormat.Csv, first.SourceFormat);
        Assert.Equal(session.SourceStorageKey, first.SourceStorageKey);
        Assert.Equal(2L, first.Revision);

        var context = firstScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await context.Datasets.AnyAsync(item => item.Id == session.DatasetId, CancellationToken));
        Assert.False(await context.DatasetVersions.AnyAsync(
            item => item.Id == session.DatasetVersionId, CancellationToken)
        );

        first.SetConfiguration(new DelimitedTextImportConfiguration(
            ',',
            CsvFileEncoding.Utf8,
            false,
            null,
            null,
            true),
            now
        );
        second.SetConfiguration(new DelimitedTextImportConfiguration(
            '|',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false),
            now
        );

        await firstScope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken);
        await Assert.ThrowsAsync<OptimisticConcurrencyException>(async () =>
        {
            await secondScope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken);
        });

        await using var verificationScope = _fixture.Services.CreateAsyncScope();
        var stored = await verificationScope.ServiceProvider.GetRequiredService<IImportSessionRepository>()
            .GetByIdAndOwnerAsync(session.Id, ownerId, CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(3L, stored.Revision);
        Assert.Equal(first.Configuration, stored.Configuration);
    }
}
