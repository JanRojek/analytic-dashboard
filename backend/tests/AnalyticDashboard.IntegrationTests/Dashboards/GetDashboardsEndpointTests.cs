using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnalyticDashboard.Api.Contracts.Dashboards;
using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Dashboards.GetDashboards;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Repositories;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class GetDashboardsEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetDashboardsEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateGetRequest(
        Guid? userId = null,
        int? page = null,
        int? pageSize = null,
        string? filters = null)
    {
        var queryParameters = new List<string>();

        if (filters is not null)
        {
            queryParameters.Add(filters);
        }

        if (page.HasValue)
        {
            queryParameters.Add($"page={page.Value}");
        }

        if (pageSize.HasValue)
        {
            queryParameters.Add($"pageSize={pageSize.Value}");
        }

        var url = "/dashboards";

        if (queryParameters.Count > 0)
        {
            url += $"?{string.Join("&", queryParameters)}";
        }

        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (userId.HasValue)
        {
            request.Headers.Add(
                TestAuthHandler.UserIdHeader,
                userId.Value.ToString()
            );
        }

        return request;
    }

    private async Task AddDataAsync(
        IReadOnlyCollection<Dashboard> dashboards)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        dbContext.Dashboards.AddRange(dashboards);
        await dbContext.SaveChangesAsync(CancellationToken);
    }

    private async Task<Dashboard[]> SeedDashboardsAsync(
        Guid userId,
        params string[] names)
    {

        var dashboards = names
            .Select(name => new Dashboard(userId, name))
            .ToArray();

        await AddDataAsync(dashboards);

        return dashboards;
    }

    private async Task SetCreatedAtUtcAsync(
        params (Dashboard Dashboard, DateTime CreatedAtUtc)[] values)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        foreach (var (dashboard, createdAtUtc) in values)
        {
            var updatedCount = await dbContext.Dashboards
                .Where(entity => entity.Id == dashboard.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        entity => entity.CreatedAtUtc,
                        createdAtUtc
                    ),
                    CancellationToken
                );

            Assert.Equal(1, updatedCount);
        }
    }

    private async Task<GetDashboardsResponse> GetSuccessfulResponseAsync(
        Guid userId,
        int? page = null,
        int? pageSize = null,
        string? filters = "sort=Newest")
    {
        using var request = CreateGetRequest(
            userId,
            page,
            pageSize,
            filters
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content
            .ReadFromJsonAsync<GetDashboardsResponse>(JsonOptions, CancellationToken);

        return Assert.IsType<GetDashboardsResponse>(result);
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnOnlyDashboardsOwnedByCurrentUser()
    {
        var userId = Guid.NewGuid();
        var foreignOwnerId = Guid.NewGuid();

        var dashboardA = new Dashboard(userId, "Dashboard A");
        var dashboardB = new Dashboard(userId, "Dashboard B");
        var otherDashboard = new Dashboard(userId, "Other dashboard");
        var foreignDashboard = new Dashboard(foreignOwnerId, "Foreign dashboard");

        await AddDataAsync(
            [dashboardA, dashboardB, otherDashboard, foreignDashboard]
        );

        var result = await GetSuccessfulResponseAsync(
            userId
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(25, result.PageSize);
        Assert.Equal(3, result.TotalCount);
        Assert.Equal(1, result.TotalPages);

        Assert.Equivalent(
            expected: new[] { dashboardA.Id, dashboardB.Id, otherDashboard.Id },
            actual: result.Items.Select(item => item.Id),
            strict: true
        );

        var itemA = Assert.Single(
            result.Items,
            item => item.Id == dashboardA.Id
        );

        Assert.Equal(dashboardA.Name, itemA.Name);
        Assert.Equal(itemA.CreatedAtUtc, itemA.LastUpdatedAtUtc);
        Assert.Equal(0, itemA.WidgetCount);
        Assert.InRange(
            itemA.CreatedAtUtc,
            dashboardA.CreatedAtUtc.AddMilliseconds(-1),
            dashboardA.CreatedAtUtc.AddMilliseconds(1)
        );
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnEmptyPage_WhenOwnerHasNoDashboards()
    {
        var userId = Guid.NewGuid();

        var result = await GetSuccessfulResponseAsync(userId);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.Page);
        Assert.Equal(25, result.PageSize);
        Assert.Equal(0, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnUnauthorized_WhenUserIsNotAuthenticated()
    {
        using var request = CreateGetRequest();
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnUnauthorized_WhenUserIdIsEmpty()
    {
        using var request = CreateGetRequest(Guid.Empty);
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnDashboardsOrderedByCreatedAtUtcDescending()
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Dashboard A",
            "Dashboard B",
            "Dashboard C"
        );

        var baseDate = new DateTime(2026, 8, 20, 10, 0, 0, DateTimeKind.Utc);

        await SetCreatedAtUtcAsync(
            (dashboards[0], baseDate),
            (dashboards[1], baseDate.AddHours(2)),
            (dashboards[2], baseDate.AddHours(1))
        );

        var result = await GetSuccessfulResponseAsync(userId);

        Assert.Equal(
            new[] { dashboards[1].Id, dashboards[2].Id, dashboards[0].Id },
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnDashboardsOrderedById_WhenCreatedAtUtcIsEqual()
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Tie breaker A",
            "Tie breaker B"
        );

        var createdAtUtc = new DateTime(2026, 8, 20, 12, 0, 0, DateTimeKind.Utc);

        await SetCreatedAtUtcAsync(
            (dashboards[0], createdAtUtc),
            (dashboards[1], createdAtUtc)
        );

        var result = await GetSuccessfulResponseAsync(userId);

        Assert.Equal(
            dashboards.Select(dashboard => dashboard.Id).OrderBy(id => id).ToArray(),
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnRequestedPage()
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Pagination A",
            "Pagination B",
            "Pagination C",
            "Pagination D",
            "Pagination E"
        );

        var baseDate = new DateTime(2026, 8, 20, 10, 0, 0, DateTimeKind.Utc);

        await SetCreatedAtUtcAsync(
            (dashboards[0], baseDate),
            (dashboards[1], baseDate.AddHours(1)),
            (dashboards[2], baseDate.AddHours(2)),
            (dashboards[3], baseDate.AddHours(3)),
            (dashboards[4], baseDate.AddHours(4))
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            page: 2,
            pageSize: 2
        );

        Assert.Equal(2, result.Page);
        Assert.Equal(2, result.PageSize);
        Assert.Equal(5, result.TotalCount);
        Assert.Equal(3, result.TotalPages);

        Assert.Equal(
            new[] { dashboards[2].Id, dashboards[1].Id },
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(999)]
    public async Task GetDashboards_ShouldReturnFirstPage_WhenPageIsOutOfRange(int page)
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Page A",
            "Page B",
            "Page C"
        );

        var baseDate = new DateTime(2026, 8, 21, 10, 0, 0, DateTimeKind.Utc);

        await SetCreatedAtUtcAsync(
            (dashboards[0], baseDate),
            (dashboards[1], baseDate.AddHours(1)),
            (dashboards[2], baseDate.AddHours(2))
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            page: page,
            pageSize: 2
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(2, result.PageSize);
        Assert.Equal(3, result.TotalCount);
        Assert.Equal(2, result.TotalPages);

        Assert.Equal(
            new[] { dashboards[2].Id, dashboards[1].Id },
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Fact]
    public async Task GetDashboards_ShouldReturnAllDashboards_WhenPageSizeExceedsDashboardCount()
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Large page A",
            "Large page B",
            "Large page C"
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            pageSize: 50
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(50, result.PageSize);
        Assert.Equal(3, result.TotalCount);
        Assert.Equal(1, result.TotalPages);

        Assert.Equivalent(
            expected: dashboards.Select(dashboard => dashboard.Id),
            actual: result.Items.Select(item => item.Id),
            strict: true
        );
    }

    [Fact]
    public async Task GetDashboards_ShouldRespectDefaultPageSize()
    {
        var userId = Guid.NewGuid();
        var names = Enumerable.Range(1, 26)
            .Select(number => $"Dashboard {number}")
            .ToArray();

        var dashboards = await SeedDashboardsAsync(userId, names);

        var firstPage = await GetSuccessfulResponseAsync(userId);
        var secondPage = await GetSuccessfulResponseAsync(userId, page: 2);

        Assert.Equal(25, firstPage.Items.Count);
        Assert.Equal(1, firstPage.Page);
        Assert.Equal(25, firstPage.PageSize);
        Assert.Equal(26, firstPage.TotalCount);
        Assert.Equal(2, firstPage.TotalPages);

        Assert.Single(secondPage.Items);
        Assert.Equal(2, secondPage.Page);
        Assert.Equal(25, secondPage.PageSize);
        Assert.Equal(26, secondPage.TotalCount);
        Assert.Equal(2, secondPage.TotalPages);

        var returnedIds = firstPage.Items
            .Concat(secondPage.Items)
            .Select(item => item.Id)
            .ToArray();

        Assert.Equal(26, returnedIds.Distinct().Count());
        Assert.Equivalent(
            expected: dashboards.Select(dashboard => dashboard.Id),
            actual: returnedIds,
            strict: true
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(101)]
    [InlineData(200)]
    public async Task GetDashboards_ShouldNormalizePageSize_WhenPageSizeIsInvalid(
        int pageSize)
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Page size normalization"
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            pageSize: pageSize
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(25, result.PageSize);
        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
        Assert.Equal(dashboards[0].Id, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task GetDashboards_ShouldAcceptMaximumPageSize()
    {
        var userId = Guid.NewGuid();
        var dashboards = await SeedDashboardsAsync(
            userId,
            "Maximum page size"
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            pageSize: 100
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(100, result.PageSize);
        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
        Assert.Equal(dashboards[0].Id, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task GetDashboards_FiltersWholeCollectionAndCountsOnlyActiveWidgets()
    {
        var owner = Guid.NewGuid();
        var foreignOwner = Guid.NewGuid();
        var source = new Dataset(owner, "Sales");
        var otherSource = new Dataset(owner, "Expenses");
        var foreignSource = new Dataset(foreignOwner, "Private");
        var first = new Dashboard(owner, "Q%_ First");
        var second = new Dashboard(owner, "Q%_ Second");
        var empty = new Dashboard(owner, "Q%_ Empty");
        var wrongName = new Dashboard(owner, "Qxx");
        var noMatch = new Dashboard(owner, "Q%_ No match");
        var foreign = new Dashboard(foreignOwner, "Q%_ Private");

        Widget Connect(Dashboard dashboard, Dataset dataset) => new(
            dashboard.Id, dataset.Id, WidgetType.BarChart, "Revenue",
            "Country", "Amount", AggregationType.Sum, new WidgetLayout(0, 0, 12, 20)
        );

        var detached = Connect(first, source);
        detached.DetachDataset();
        var deleted = Connect(empty, source);
        deleted.DetachDataset();
        deleted.MarkDeleted();
        var referenceTime = DateTime.UtcNow;
        first.MarkUpdated(referenceTime.AddDays(-1));
        second.MarkUpdated(referenceTime.AddDays(-12));
        noMatch.MarkUpdated(referenceTime.AddDays(-40));

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(
            source, otherSource, foreignSource, first, second, empty, wrongName, noMatch, foreign,
            Connect(first, source), Connect(second, otherSource), Connect(wrongName, source),
            Connect(noMatch, source), Connect(foreign, foreignSource), detached, deleted
        );
        await db.SaveChangesAsync(CancellationToken);

        var search = Uri.EscapeDataString("q%_");
        var page = await GetSuccessfulResponseAsync(
            owner,
            page: 2,
            pageSize: 1,
            filters: $"search={search}&content=ContainsWidgets&datasetId={source.Id}"
                     + $"&datasetId={otherSource.Id}&updated=Last7Days&updated=Days8To30&sort=MostWidgets"
        );
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.TotalPages);
        var item = Assert.Single(page.Items);
        Assert.Equal(second.Id, item.Id);
        Assert.Equal(1, item.WidgetCount);

        var both = await GetSuccessfulResponseAsync(
            owner, filters: $"search={search}&content=Empty&content=ContainsWidgets");
        Assert.Equal(4, both.TotalCount);
        Assert.Equal(2, Assert.Single(both.Items, item => item.Id == first.Id).WidgetCount);

        var emptyPage = await GetSuccessfulResponseAsync(owner, filters: "content=Empty");
        Assert.Equal(empty.Id, Assert.Single(emptyPage.Items).Id);
        Assert.Equal(0, Assert.Single(emptyPage.Items).WidgetCount);

        var foreignSources = await GetSuccessfulResponseAsync(
            owner, filters: $"datasetId={foreignSource.Id}");
        Assert.Empty(foreignSources.Items);
    }

    [Fact]
    public async Task GetDashboards_SortsEveryModeWithStableIdTiesAndUnknownDatesLast()
    {
        var owner = Guid.NewGuid();
        var source = new Dataset(owner, "Source");
        var alpha = new Dashboard(owner, "Alpha");
        var beta = new Dashboard(owner, "Beta");
        var unknown = new Dashboard(owner, "Zulu");
        var baseline = new DateTime(2026, 8, 20, 10, 0, 0, DateTimeKind.Utc);
        alpha.MarkUpdated(baseline.AddHours(1));
        beta.MarkUpdated(baseline.AddHours(2));

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(
            source, alpha, beta, unknown,
            new Widget(beta.Id, source.Id, WidgetType.BarChart, "Revenue", "Country",
                "Amount", AggregationType.Sum, new WidgetLayout(0, 0, 12, 20))
        );
        await db.SaveChangesAsync(CancellationToken);

        await SetCreatedAtUtcAsync(
            (alpha, baseline.AddHours(2)), (beta, baseline), (unknown, baseline.AddHours(1))
        );
        await db.Dashboards.Where(dashboard => dashboard.Id == unknown.Id)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(dashboard => dashboard.LastUpdatedAtUtc, (DateTime?)null),
                CancellationToken
            );

        var tiedById = new[] { alpha.Id, unknown.Id }.Order().ToArray();
        (string? Sort, Guid[] Ids)[] cases =
        [
            (null, [beta.Id, alpha.Id, unknown.Id]),
            ("LastUpdated", [beta.Id, alpha.Id, unknown.Id]),
            ("Newest", [alpha.Id, unknown.Id, beta.Id]),
            ("Oldest", [beta.Id, unknown.Id, alpha.Id]),
            ("NameAscending", [alpha.Id, beta.Id, unknown.Id]),
            ("NameDescending", [unknown.Id, beta.Id, alpha.Id]),
            ("MostWidgets", [beta.Id, .. tiedById]),
            ("FewestWidgets", [.. tiedById, beta.Id])
        ];

        foreach (var (sort, ids) in cases)
        {
            var result = await GetSuccessfulResponseAsync(
                owner, filters: sort is null ? null : $"sort={sort}");
            Assert.Equal(ids, result.Items.Select(item => item.Id));
            Assert.Null(Assert.Single(result.Items, item => item.Id == unknown.Id).LastUpdatedAtUtc);
        }
    }

    [Theory]
    [InlineData("content=Unknown")]
    [InlineData("updated=0")]
    [InlineData("sort=Unknown")]
    [InlineData("datasetId=invalid")]
    public async Task GetDashboards_RejectsInvalidFilters(string filters)
    {
        using var request = CreateGetRequest(Guid.NewGuid(), filters: filters);
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Lists_UseTheSameNonOverlappingUtcRangesAndPlaceUnknownDatesLast()
    {
        var owner = Guid.NewGuid();
        var now = new DateTime(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc);
        var dates = new DateTime?[]
        {
            now,
            now.AddDays(-7),
            now.AddDays(-7).AddSeconds(-1),
            now.AddDays(-30),
            now.AddDays(-30).AddSeconds(-1),
            null
        };
        var dashboards = dates.Select((_, index) => new Dashboard(owner, $"Board {index}")).ToArray();
        var datasets = dates.Select((_, index) => new Dataset(owner, $"Data {index}")).ToArray();

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        for (var index = 0; index < dates.Length; index++)
        {
            db.Entry(dashboards[index]).State = EntityState.Added;
            db.Entry(dashboards[index]).Property(item => item.LastUpdatedAtUtc).CurrentValue = dates[index];
            db.Entry(datasets[index]).State = EntityState.Added;
            db.Entry(datasets[index]).Property(item => item.LastUpdatedAtUtc).CurrentValue = dates[index];
        }

        await db.SaveChangesAsync(CancellationToken);

        var clock = new FixedClock(now);
        var dashboardRepository = new DashboardRepository(db, clock);
        var datasetRepository = new DatasetRepository(db, clock);
        (LastUpdatedRange[] Ranges, int[] Indexes)[] cases =
        [
            ([LastUpdatedRange.Last7Days], [0, 1]),
            ([LastUpdatedRange.Days8To30], [2, 3]),
            ([LastUpdatedRange.OlderThan30Days], [4]),
            ([LastUpdatedRange.Last7Days, LastUpdatedRange.OlderThan30Days], [0, 1, 4]),
            ([], [0, 1, 2, 3, 4, 5])
        ];

        foreach (var (ranges, indexes) in cases)
        {
            var dashboardPage = await dashboardRepository.GetPageByOwnerAsync(
                new(owner, new(), null, [], [], ranges, DashboardSort.LastUpdated),
                CancellationToken
            );
            var datasetPage = await datasetRepository.GetPageByOwnerAsync(
                new(owner, new(), null, false, [], [], ranges, DatasetSort.LastUpdated),
                CancellationToken
            );

            Assert.Equal(indexes.Select(index => dashboards[index].Id), dashboardPage.Items.Select(item => item.Id));
            Assert.Equal(indexes.Select(index => datasets[index].Id), datasetPage.Items.Select(item => item.Id));
            Assert.Equal(indexes.Select(index => dates[index]), datasetPage.Items.Select(item => item.LastUpdatedAtUtc));
        }
    }

    [Fact]
    public async Task GetDashboards_ProjectsOnlyActiveWidgetsInTheTopCropForEachPage()
    {
        var owner = Guid.NewGuid();
        var source = new Dataset(owner, "Sales");
        var first = new Dashboard(owner, "First");
        var second = new Dashboard(owner, "Second");
        var empty = new Dashboard(owner, "Empty");

        Widget AddWidget(Dashboard dashboard, int x, int y) => new(
            dashboard.Id, source.Id, WidgetType.LineChart, "Trend", "Date", "Revenue",
            AggregationType.Sum, new WidgetLayout(x, y, 6, 14)
        );

        int[] visibleRows = [0, 14, 31];
        var visible = visibleRows.SelectMany(y => new[] { 0, 6, 12, 18 }.Select(x => AddWidget(first, x, y)));
        var archived = AddWidget(first, 0, 0);
        archived.DetachDataset();
        archived.MarkDeleted();
        var detached = AddWidget(second, 0, 0);
        detached.DetachDataset();

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(source, first, second, empty, AddWidget(first, 0, 60), AddWidget(second, 0, 32), archived, detached);
        db.Widgets.AddRange(visible.Reverse());
        await db.SaveChangesAsync(CancellationToken);

        var firstPage = await GetSuccessfulResponseAsync(owner, page: 2, pageSize: 1, filters: "sort=NameAscending");
        var firstItem = Assert.Single(firstPage.Items);
        Assert.Equal(first.Id, firstItem.Id);
        Assert.Equal(13, firstItem.WidgetCount);
        Assert.Equal(12, firstItem.ThumbnailWidgets.Count);
        Assert.Equal(visibleRows, firstItem.ThumbnailWidgets.Select(widget => widget.Y).Distinct());
        Assert.Equal(new[] { 0, 6, 12, 18 }, firstItem.ThumbnailWidgets.Take(4).Select(widget => widget.X));
        Assert.All(firstItem.ThumbnailWidgets, widget =>
        {
            Assert.Equal(WidgetType.LineChart, widget.Type);
            Assert.Equal(6, widget.Width);
            Assert.Equal(14, widget.Height);
        });

        var secondPage = await GetSuccessfulResponseAsync(owner, page: 3, pageSize: 1, filters: "sort=NameAscending");
        var secondItem = Assert.Single(secondPage.Items);
        Assert.Equal(second.Id, secondItem.Id);
        Assert.Equal(2, secondItem.WidgetCount);
        Assert.Equal(0, Assert.Single(secondItem.ThumbnailWidgets).Y);

        var emptyPage = await GetSuccessfulResponseAsync(owner, pageSize: 1, filters: "sort=NameAscending");
        Assert.Empty(Assert.Single(emptyPage.Items).ThumbnailWidgets);
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
