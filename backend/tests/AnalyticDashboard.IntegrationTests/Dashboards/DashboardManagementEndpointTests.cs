using System.Net;
using System.Net.Http.Json;

using AnalyticDashboard.Api.Contracts.Dashboards;
using AnalyticDashboard.Application.Dashboards.DuplicateDashboard;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Repositories;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class DashboardManagementEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public DashboardManagementEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Rename_NormalizesNameAndOnlyChangesDateForAnActualRename()
    {
        var owner = Guid.NewGuid();
        var dashboard = new Dashboard(owner, "Original");
        var dataset = new Dataset(owner, "Sales");
        var widget = AddWidget(dashboard, dataset, 0);
        var previousUpdate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        dashboard.MarkUpdated(previousUpdate);
        dashboard.AdvanceRevision();

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(dashboard, dataset, widget);
        await db.SaveChangesAsync(CancellationToken);

        var unicodeName = string.Concat(Enumerable.Repeat("🚀", Dashboard.MaxNameLength));
        var url = $"/dashboards/{dashboard.Id}";
        using var renamed = await SendAsync(HttpMethod.Patch, url, owner, $" \u2003{unicodeName}  ");
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);

        var saved = await db.Dashboards.AsNoTracking().SingleAsync(item => item.Id == dashboard.Id, CancellationToken);
        Assert.Equal(unicodeName, saved.Name);
        Assert.True(saved.LastUpdatedAtUtc > previousUpdate);
        Assert.Equal(1, saved.Revision);
        Assert.Equal(dashboard.CreatedAtUtc, saved.CreatedAtUtc, TimeSpan.FromMilliseconds(1));

        using var same = await SendAsync(HttpMethod.Patch, url, owner, $" {unicodeName} ");
        Assert.Equal(HttpStatusCode.NoContent, same.StatusCode);
        var afterNoOp = await db.Dashboards.AsNoTracking().SingleAsync(item => item.Id == dashboard.Id, CancellationToken);
        Assert.Equal(saved.LastUpdatedAtUtc, afterNoOp.LastUpdatedAtUtc);
        Assert.Equal(saved.Revision, afterNoOp.Revision);

        var untouched = await db.Widgets.AsNoTracking().SingleAsync(item => item.DashboardId == dashboard.Id, CancellationToken);
        Assert.Equal(widget.Id, untouched.Id);
        Assert.Equal(widget.Title, untouched.Title);
        Assert.Equal(widget.DatasetId, untouched.DatasetId);
        Assert.Equal(widget.Layout, untouched.Layout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Management_RejectsInvalidNamesAndDoesNotExamineForeignDashboards(bool duplicate)
    {
        var dashboard = new Dashboard(Guid.NewGuid(), "Original");
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Add(dashboard);
        await db.SaveChangesAsync(CancellationToken);
        await db.Entry(dashboard).ReloadAsync(CancellationToken);

        var method = duplicate ? HttpMethod.Post : HttpMethod.Patch;
        var suffix = duplicate ? "/duplicate" : "";
        var url = $"/dashboards/{dashboard.Id}{suffix}";
        foreach (var name in new[] { null, " \t", "Sales\0name", new string('a', Dashboard.MaxNameLength + 1) })
        {
            using var invalid = await SendAsync(method, url, dashboard.OwnerId, name);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using var foreign = await SendAsync(method, url, Guid.NewGuid(), "Valid name");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var missing = await SendAsync(method, $"/dashboards/{Guid.NewGuid()}{suffix}", dashboard.OwnerId, "Valid name");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var saved = Assert.Single(await db.Dashboards.AsNoTracking()
            .Where(item => item.OwnerId == dashboard.OwnerId)
            .ToListAsync(CancellationToken));
        Assert.Equal(dashboard.Name, saved.Name);
        Assert.Equal(dashboard.LastUpdatedAtUtc, saved.LastUpdatedAtUtc);
    }

    [Fact]
    public async Task Duplicate_PreservesOnlyActiveSavedWidgetsWithNewIdentities()
    {
        var owner = Guid.NewGuid();
        var dashboard = new Dashboard(owner, "Original");
        dashboard.AdvanceRevision();
        var previousUpdate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        dashboard.MarkUpdated(previousUpdate);
        var dataset = new Dataset(owner, "Sales");
        var linked = AddWidget(dashboard, dataset, 20);
        var detached = AddWidget(dashboard, dataset, 40);
        detached.DetachDataset();
        var archived = AddWidget(dashboard, dataset, 60);
        archived.DetachDataset();
        archived.MarkDeleted();

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(dashboard, dataset, linked, detached, archived);
        await db.SaveChangesAsync(CancellationToken);

        using var response = await SendAsync(HttpMethod.Post, $"/dashboards/{dashboard.Id}/duplicate", owner, " Copy ");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = Assert.IsType<CreateDashboardResponse>(
            await response.Content.ReadFromJsonAsync<CreateDashboardResponse>(CancellationToken));
        Assert.NotEqual(dashboard.Id, body.Id);
        Assert.Equal($"/dashboards/{body.Id}", response.Headers.Location?.ToString());

        var dashboards = await db.Dashboards.AsNoTracking().Where(item => item.OwnerId == owner)
            .ToDictionaryAsync(item => item.Id, CancellationToken);
        Assert.Equal(2, dashboards.Count);
        var copy = dashboards[body.Id];
        Assert.Equal("Copy", copy.Name);
        Assert.Equal(0, copy.Revision);
        Assert.Equal(copy.CreatedAtUtc, copy.LastUpdatedAtUtc);
        Assert.True(copy.LastUpdatedAtUtc > previousUpdate);
        Assert.Equal(1, dashboards[dashboard.Id].Revision);
        Assert.Equal(previousUpdate, dashboards[dashboard.Id].LastUpdatedAtUtc);
        Assert.Equal("Original", dashboards[dashboard.Id].Name);

        var copiedWidgets = await db.Widgets.IgnoreQueryFilters().AsNoTracking()
            .Where(widget => widget.DashboardId == copy.Id)
            .OrderBy(widget => widget.Layout.Y)
            .ToListAsync(CancellationToken);
        Assert.Equal(2, copiedWidgets.Count);
        foreach (var (original, copied) in new[] { linked, detached }.Zip(copiedWidgets))
        {
            Assert.NotEqual(original.Id, copied.Id);
            Assert.Equal(original.DatasetId, copied.DatasetId);
            Assert.Equal(original.Title, copied.Title);
            Assert.Equal(original.Type, copied.Type);
            Assert.Equal(original.Layout, copied.Layout);
            Assert.Equal(original.Aggregation, copied.Aggregation);
            Assert.Equal(original.GroupByColumn, copied.GroupByColumn);
            Assert.Equal(original.MeasureColumn, copied.MeasureColumn);
            Assert.False(copied.IsDeleted);
        }

        Assert.Equal(3, await db.Widgets.IgnoreQueryFilters()
            .CountAsync(widget => widget.DashboardId == dashboard.Id, CancellationToken));
        Assert.Equal(1, await db.Datasets.CountAsync(item => item.OwnerId == owner, CancellationToken));
    }

    [Fact]
    public async Task Duplicate_RejectsForeignDatasetReferencesWithoutMakingACopy()
    {
        var dashboard = new Dashboard(Guid.NewGuid(), "Original");
        var foreignDataset = new Dataset(Guid.NewGuid(), "Private");

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(dashboard, foreignDataset, AddWidget(dashboard, foreignDataset, 0));
        await db.SaveChangesAsync(CancellationToken);

        using var response = await SendAsync(
            HttpMethod.Post, $"/dashboards/{dashboard.Id}/duplicate", dashboard.OwnerId, "Copy");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, await db.Dashboards.CountAsync(item => item.OwnerId == dashboard.OwnerId, CancellationToken));
    }

    [Fact]
    public async Task Duplicate_RollsBackDashboardAndWidgetsIfTheWriteFailsBeforeCommit()
    {
        var dashboard = new Dashboard(Guid.NewGuid(), "Original");
        var dataset = new Dataset(dashboard.OwnerId, "Sales");

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(dashboard, dataset, AddWidget(dashboard, dataset, 0));
        await db.SaveChangesAsync(CancellationToken);

        var handler = new DuplicateDashboardHandler(
            new DashboardRepository(db, TimeProvider.System),
            new WidgetRepository(db),
            new DatasetRepository(db, TimeProvider.System),
            new OwnerWriteTransactionFactory(db),
            new FailingUnitOfWork(db)
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(
            new DuplicateDashboardCommand(dashboard.Id, dashboard.OwnerId, "Copy"), CancellationToken));

        await using var verification = _fixture.Services.CreateAsyncScope();
        var reader = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await reader.Dashboards.CountAsync(item => item.OwnerId == dashboard.OwnerId, CancellationToken));
        var remainingWidget = await reader.Widgets.SingleAsync(widget => widget.DatasetId == dataset.Id, CancellationToken);
        Assert.Equal(dashboard.Id, remainingWidget.DashboardId);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Guid owner, string? name)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Content = JsonContent.Create(new { name });
        request.Headers.Add(TestAuthHandler.UserIdHeader, owner.ToString());
        return await _fixture.Client.SendAsync(request, CancellationToken);
    }

    private static Widget AddWidget(Dashboard dashboard, Dataset dataset, int y) => new(
        dashboard.Id,
        dataset.Id,
        WidgetType.LineChart,
        $"Trend {y}",
        "Date",
        "Revenue",
        AggregationType.Sum,
        new WidgetLayout(0, y, 12, 20)
    );

    private sealed class FailingUnitOfWork(AppDbContext db) : IUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await db.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException("Simulated failure before commit.");
        }
    }
}
