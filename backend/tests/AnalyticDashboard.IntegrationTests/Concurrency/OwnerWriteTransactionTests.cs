using System.Data.Common;

using AnalyticDashboard.Application.Dashboards.DeleteDashboard;
using AnalyticDashboard.Application.Dashboards.DuplicateDashboard;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Widgets.UpdateDashboardWidgets;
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

public sealed class OwnerWriteTransactionTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public OwnerWriteTransactionTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DashboardAndDatasetDeletion_ShouldPreserveCleanup_InBothOrders(bool dashboardFirst)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellationToken = deadline.Token;
        var resourceOwnerId = Guid.NewGuid();
        var dashboard = new Dashboard(resourceOwnerId, "Dashboard");
        var dataset = new Dataset(resourceOwnerId, "Dataset");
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
        context.AddRange(dashboard, dataset, widget);
        await context.SaveChangesAsync(cancellationToken);

        async Task DeleteDashboardAsync(AppDbContext writer)
        {
            var handler = new DeleteDashboardHandler(
                new DashboardRepository(writer, TimeProvider.System),
                new OwnerWriteTransactionFactory(writer)
            );
            var result = await handler.HandleAsync(
                new DeleteDashboardCommand(dashboard.Id, resourceOwnerId),
                cancellationToken
            );

            Assert.IsType<DeleteDashboardResult.Success>(result);
        }

        async Task DeleteDatasetAsync(AppDbContext writer)
        {
            var store = new DatasetDeletionStore(
                writer,
                new StorageCleanupQueue(writer),
                new OwnerWriteTransactionFactory(writer),
                TimeProvider.System
            );
            var result = await store.DeleteAsync(dataset.Id, resourceOwnerId, cancellationToken);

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
        var resourceOwnerId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var session = new ImportSession(
            resourceOwnerId,
            ImportSourceFormat.Csv,
            "sales.csv",
            12,
            now,
            TimeSpan.FromHours(1)
        );
        var configuration = new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false);
        ImportColumnDefinition[] columns = [new("Amount", "BIGINT")];

        session.MarkReady(now);
        session.SetPreview(new DelimitedTextImportPlan(configuration, columns), now);
        session.SetValidatedPlan(new DelimitedTextImportPlan(configuration, columns, validatedRowCount: 1), now);

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.AddRange(session);
        await context.SaveChangesAsync(cancellationToken);

        async Task ConfirmAsync(AppDbContext writer)
        {
            var store = new ImportSessionConfirmationStore(
                writer,
                new OwnerWriteTransactionFactory(writer),
                TimeProvider.System
            );
            var result = await store.ConfirmAsync(
                session.Id,
                resourceOwnerId,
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
                new OwnerWriteTransactionFactory(writer),
                new StorageCleanupQueue(writer),
                TimeProvider.System,
                Options.Create(new ImportSessionOptions())
            );
            var result = await store.CancelAsync(session.Id, resourceOwnerId, cancellationToken);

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

    [Theory]
    [InlineData("Autosave", true)]
    [InlineData("Autosave", false)]
    [InlineData("DeleteDashboard", true)]
    [InlineData("DeleteDashboard", false)]
    [InlineData("DeleteDataset", true)]
    [InlineData("DeleteDataset", false)]
    public async Task Duplicate_ObservesOneCommittedStateUnderTheOwnerLock(string operation, bool duplicateFirst)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellationToken = deadline.Token;
        var owner = Guid.NewGuid();
        var dashboard = new Dashboard(owner, "Dashboard");
        var dataset = new Dataset(owner, "Source");
        var initialLayout = new WidgetLayout(0, 0, 12, 20);
        var savedLayout = new WidgetLayout(12, 20, 12, 20);
        var widget = new Widget(
            dashboard.Id, dataset.Id, WidgetType.BarChart, "Widget", "Country", "Amount",
            AggregationType.Sum, initialLayout
        );

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.AddRange(dashboard, dataset, widget);
        await context.SaveChangesAsync(cancellationToken);

        DuplicateDashboardResult? duplicate = null;
        async Task DuplicateAsync(AppDbContext writer)
        {
            var handler = new DuplicateDashboardHandler(
                new DashboardRepository(writer, TimeProvider.System),
                new WidgetRepository(writer),
                new DatasetRepository(writer, TimeProvider.System),
                new OwnerWriteTransactionFactory(writer),
                writer
            );
            duplicate = await handler.HandleAsync(new(dashboard.Id, owner, "Copy"), cancellationToken);
        }

        async Task ChangeSourceAsync(AppDbContext writer)
        {
            var transactionFactory = new OwnerWriteTransactionFactory(writer);

            switch (operation)
            {
                case "Autosave":
                    var handler = new UpdateDashboardWidgetsHandler(
                        new DashboardRepository(writer, TimeProvider.System),
                        new DatasetRepository(writer, TimeProvider.System),
                        new WidgetRepository(writer),
                        transactionFactory,
                        writer,
                        TimeProvider.System
                    );
                    var saved = new DashboardWidgetUpdate(
                        widget.Id, dataset.Id, WidgetType.LineChart, "Updated", "Country",
                        "Amount", AggregationType.Max, savedLayout
                    );
                    Assert.IsType<UpdateDashboardWidgetsResult.Success>(await handler.HandleAsync(
                        new(dashboard.Id, owner, [saved], 0), cancellationToken));
                    break;

                case "DeleteDashboard":
                    var deletion = new DeleteDashboardHandler(
                        new DashboardRepository(writer, TimeProvider.System), transactionFactory);
                    Assert.IsType<DeleteDashboardResult.Success>(await deletion.HandleAsync(
                        new(dashboard.Id, owner), cancellationToken));
                    break;

                case "DeleteDataset":
                    var store = new DatasetDeletionStore(
                        writer, new StorageCleanupQueue(writer), transactionFactory, TimeProvider.System);
                    Assert.Equal(DatasetDeletionOutcome.Deleted,
                        await store.DeleteAsync(dataset.Id, owner, cancellationToken));
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        await RunInOrderAsync(
            context,
            duplicateFirst ? DuplicateAsync : ChangeSourceAsync,
            duplicateFirst ? ChangeSourceAsync : DuplicateAsync,
            cancellationToken
        );

        if (operation == "DeleteDashboard" && !duplicateFirst)
        {
            Assert.IsType<DuplicateDashboardResult.NotFound>(duplicate);
            Assert.False(await context.Dashboards.AnyAsync(item => item.OwnerId == owner, cancellationToken));
            return;
        }

        var copyId = Assert.IsType<DuplicateDashboardResult.Success>(duplicate).Id;
        var copy = await context.Dashboards.SingleAsync(item => item.Id == copyId, cancellationToken);
        var copied = await context.Widgets.SingleAsync(item => item.DashboardId == copyId, cancellationToken);
        Assert.NotEqual(widget.Id, copied.Id);

        var autosaveFirst = operation == "Autosave" && !duplicateFirst;
        Assert.Equal(autosaveFirst ? savedLayout : initialLayout, copied.Layout);
        Assert.Equal(autosaveFirst ? "Updated" : "Widget", copied.Title);
        Assert.Equal(autosaveFirst ? WidgetType.LineChart : WidgetType.BarChart, copied.Type);
        Assert.Equal(autosaveFirst ? AggregationType.Max : AggregationType.Sum, copied.Aggregation);
        Assert.Equal(operation == "DeleteDataset" ? null : dataset.Id, copied.DatasetId);
        Assert.Equal(operation == "DeleteDataset" && duplicateFirst ? 1 : 0, copy.Revision);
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
        var gate = new OwnerLockGate();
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

    private sealed class OwnerLockGate : DbCommandInterceptor
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
