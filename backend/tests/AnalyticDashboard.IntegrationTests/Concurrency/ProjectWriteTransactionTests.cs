using System.Data.Common;

using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.DeleteDashboard;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Repositories;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Npgsql;

namespace AnalyticDashboard.IntegrationTests.Concurrency;

public sealed class ProjectWriteTransactionTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public ProjectWriteTransactionTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task BeginAsync_ShouldBlockConcurrentProjectWrites_UntilTransactionEnds()
    {
        var project = new Project(Guid.NewGuid(), "Concurrency test");

        await using (var seedScope = _fixture.Services.CreateAsyncScope())
        {
            var context = seedScope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            context.Projects.Add(project);
            await context.SaveChangesAsync(CancellationToken);
        }

        await using var firstScope = _fixture.Services.CreateAsyncScope();
        await using var secondScope = _fixture.Services.CreateAsyncScope();

        var transactionFactory = firstScope.ServiceProvider
            .GetRequiredService<IProjectWriteTransactionFactory>();

        var secondContext = secondScope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        await using (var transaction = await transactionFactory.BeginAsync(
            project.Id,
            project.OwnerId,
            CancellationToken
        ))
        {
            Assert.NotNull(transaction);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => secondContext.Projects
                    .FromSqlInterpolated($"""
                        SELECT *
                        FROM projects
                        WHERE "Id" = {project.Id}
                        FOR NO KEY UPDATE NOWAIT
                        """)
                    .AsNoTracking()
                    .ToListAsync(CancellationToken)
            );

            var postgresException = Assert.IsType<PostgresException>(
                exception.InnerException
            );

            Assert.Equal(
                PostgresErrorCodes.LockNotAvailable,
                postgresException.SqlState
            );
        }

        var projects = await secondContext.Projects
            .FromSqlInterpolated($"""
                SELECT *
                FROM projects
                WHERE "Id" = {project.Id}
                FOR NO KEY UPDATE NOWAIT
                """)
            .AsNoTracking()
            .ToListAsync(CancellationToken);

        Assert.Single(projects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DashboardAndDatasetDeletion_ShouldPreserveCleanup_InBothOrders(bool dashboardFirst)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellationToken = deadline.Token;
        var project = new Project(Guid.NewGuid(), "Concurrent deletion project");
        var dashboard = new Dashboard(project.Id, project.OwnerId, "Dashboard");
        var dataset = new Dataset(project.Id, project.OwnerId, "Dataset");
        var widget = new Widget(
            dashboard.Id,
            dataset.Id,
            WidgetType.BarChart,
            "Widget",
            "Country",
            "Amount",
            AggregationType.Sum,
            new WidgetLayout(0, 0, 12, 20)
        );

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.AddRange(project, dashboard, dataset, widget);
        await context.SaveChangesAsync(cancellationToken);

        async Task DeleteDashboardAsync(AppDbContext writer)
        {
            var handler = new DeleteDashboardHandler(
                new DashboardRepository(writer),
                new ProjectWriteTransactionFactory(writer)
            );
            var result = await handler.HandleAsync(
                new DeleteDashboardCommand(dashboard.Id, project.Id, project.OwnerId),
                cancellationToken
            );

            Assert.IsType<DeleteDashboardResult.Success>(result);
        }

        async Task DeleteDatasetAsync(AppDbContext writer)
        {
            var store = new DatasetDeletionStore(
                writer,
                new StorageCleanupQueue(writer),
                new ProjectWriteTransactionFactory(writer)
            );
            var result = await store.DeleteAsync(dataset.Id, project.Id, project.OwnerId, cancellationToken);

            Assert.Equal(DatasetDeletionOutcome.Deleted, result);
        }

        await RunInOrderAsync(
            context,
            dashboardFirst ? DeleteDashboardAsync : DeleteDatasetAsync,
            dashboardFirst ? DeleteDatasetAsync : DeleteDashboardAsync,
            cancellationToken
        );

        Assert.False(await context.Datasets.AnyAsync(item => item.Id == dataset.Id, cancellationToken));
        Assert.False(await context.Dashboards.AnyAsync(item => item.Id == dashboard.Id, cancellationToken));
        Assert.False(await context.Widgets.AnyAsync(item => item.Id == widget.Id, cancellationToken));
        Assert.Equal(1, await context.StorageCleanupJobs.CountAsync(
            job => job.DatasetId == dataset.Id,
            cancellationToken
        ));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmAndCancel_ShouldPreserveOwnershipOfTheSource_InBothOrders(bool confirmFirst)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellationToken = deadline.Token;
        var project = new Project(Guid.NewGuid(), "Concurrent import session project");
        var now = DateTime.UtcNow;
        var session = new ImportSession(project.Id, project.OwnerId, "sales.csv", 12, now, TimeSpan.FromHours(1));
        var configuration = new CsvImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false);
        CsvImportColumn[] columns = [new("Amount", "BIGINT")];

        session.MarkReady(now);
        session.SetPreview(new CsvImportPlan(configuration, columns), now);
        session.SetValidatedPlan(new CsvImportPlan(configuration, columns, validatedRowCount: 1), now);

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.AddRange(project, session);
        await context.SaveChangesAsync(cancellationToken);

        async Task ConfirmAsync(AppDbContext writer)
        {
            var store = new ImportSessionConfirmationStore(
                writer,
                new ProjectWriteTransactionFactory(writer),
                TimeProvider.System
            );
            var result = await store.ConfirmAsync(
                session.Id,
                project.Id,
                project.OwnerId,
                session.Revision,
                "Sales",
                cancellationToken
            );

            Assert.IsType(
                confirmFirst
                    ? typeof(ImportSessionConfirmationResult.Accepted)
                    : typeof(ImportSessionConfirmationResult.NotFound),
                result
            );
        }

        async Task CancelAsync(AppDbContext writer)
        {
            var store = new ImportSessionLifecycleStore(
                writer,
                new ProjectWriteTransactionFactory(writer),
                new StorageCleanupQueue(writer),
                TimeProvider.System,
                Options.Create(new ImportSessionOptions())
            );
            var result = await store.CancelAsync(session.Id, project.Id, project.OwnerId, cancellationToken);

            Assert.IsType(
                confirmFirst
                    ? typeof(CancelImportSessionResult.AlreadyConfirmed)
                    : typeof(CancelImportSessionResult.Cancelled),
                result
            );
        }

        await RunInOrderAsync(
            context,
            confirmFirst ? ConfirmAsync : CancelAsync,
            confirmFirst ? CancelAsync : ConfirmAsync,
            cancellationToken
        );

        var savedSession = await context.ImportSessions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == session.Id, cancellationToken);
        var job = await context.ImportJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.DatasetVersionId == session.DatasetVersionId, cancellationToken);

        Assert.Equal(confirmFirst, await context.Datasets.AnyAsync(
            item => item.Id == session.DatasetId,
            cancellationToken
        ));
        Assert.Equal(!confirmFirst, await context.StorageCleanupJobs.AnyAsync(
            item => item.DatasetId == session.DatasetId,
            cancellationToken
        ));

        if (confirmFirst)
        {
            Assert.NotNull(savedSession);
            Assert.NotNull(job);
            Assert.Equal(ImportSessionStatus.Confirmed, savedSession.Status);
            Assert.Equal(job.Id, savedSession.ConfirmedImportJobId);
            Assert.Equal(session.SourceStorageKey, job.SourceStorageKey);
        }
        else
        {
            Assert.Null(savedSession);
            Assert.Null(job);
        }
    }

    private static async Task RunInOrderAsync(
        AppDbContext observer,
        Func<AppDbContext, Task> first,
        Func<AppDbContext, Task> second,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(observer.Database.GetConnectionString())
            .Options;
        var gate = new ProjectLockGate();
        await using var firstContext = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>(options).AddInterceptors(gate).Options
        );
        await using var secondContext = new AppDbContext(options);
        await firstContext.Database.OpenConnectionAsync(cancellationToken);
        await secondContext.Database.OpenConnectionAsync(cancellationToken);

        var firstPid = ((NpgsqlConnection)firstContext.Database.GetDbConnection()).ProcessID;
        var secondPid = ((NpgsqlConnection)secondContext.Database.GetDbConnection()).ProcessID;
        var firstWrite = first(firstContext);
        Task? secondWrite = null;

        try
        {
            await gate.Reached.Task.WaitAsync(cancellationToken);

            secondWrite = second(secondContext);
            await PostgresLockObserver.WaitForBlockerAsync(observer, secondPid, firstPid, cancellationToken);
        }
        finally
        {
            gate.Release.TrySetResult();
            await Task.WhenAll(firstWrite, secondWrite ?? Task.CompletedTask).WaitAsync(cancellationToken);
        }
    }

    private sealed class ProjectLockGate : DbCommandInterceptor
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR NO KEY UPDATE OF project", StringComparison.Ordinal))
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
