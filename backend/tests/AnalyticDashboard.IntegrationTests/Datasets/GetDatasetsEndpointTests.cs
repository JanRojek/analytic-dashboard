using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Datasets;

public sealed class GetDatasetsEndpointTests : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetDatasetsEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateGetRequest(
        Guid? userId = null,
        int? page = null,
        int? pageSize = null,
        string? search = null,
        bool? readyOnly = null,
        string[]? statuses = null,
        string[]? quality = null,
        string? sort = null,
        string[]? updated = null)
    {
        var queryParameters = new List<string>();

        if (page.HasValue)
        {
            queryParameters.Add($"page={page.Value}");
        }

        if (pageSize.HasValue)
        {
            queryParameters.Add($"pageSize={pageSize.Value}");
        }

        if (search is not null)
        {
            queryParameters.Add($"search={Uri.EscapeDataString(search)}");
        }

        if (readyOnly.HasValue)
        {
            queryParameters.Add($"readyOnly={readyOnly.Value.ToString().ToLowerInvariant()}");
        }

        if (statuses is not null)
        {
            queryParameters.AddRange(statuses.Select(status =>
                $"status={Uri.EscapeDataString(status)}"
            ));
        }

        if (quality is not null)
        {
            queryParameters.AddRange(quality.Select(filter =>
                $"quality={Uri.EscapeDataString(filter)}"
            ));
        }

        if (updated is not null)
        {
            queryParameters.AddRange(updated.Select(range =>
                $"updated={Uri.EscapeDataString(range)}"
            ));
        }

        if (sort is not null)
        {
            queryParameters.Add($"sort={Uri.EscapeDataString(sort)}");
        }

        var url = "/datasets";

        if (queryParameters.Count > 0)
        {
            url += $"?{string.Join("&", queryParameters)}";
        }

        var request = new HttpRequestMessage(
            HttpMethod.Get,
            url
        );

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
        IReadOnlyCollection<Dataset> datasets)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        dbContext.Datasets.AddRange(datasets);

        await dbContext.SaveChangesAsync(CancellationToken);
    }

    private async Task AddVersionsAndSetCurrentAsync(
        IReadOnlyCollection<DatasetVersion> versions,
        params (Dataset Dataset, DatasetVersion Version)[] currentVersions)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        dbContext.DatasetVersions.AddRange(versions);
        await dbContext.SaveChangesAsync(CancellationToken);

        foreach (var (dataset, version) in currentVersions)
        {
            Assert.Equal(dataset.Id, version.DatasetId);

            var updatedCount = await dbContext.Datasets
                .Where(entity => entity.Id == dataset.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        entity => entity.CurrentVersionId,
                        version.Id
                    ),
                    CancellationToken
                );

            Assert.Equal(1, updatedCount);
        }
    }

    private async Task<Dataset[]> SeedDatasetsAsync(
        Guid userId,
        params string[] names)
    {

        var datasets = names
            .Select(name => new Dataset(userId, name))
            .ToArray();

        await AddDataAsync(
            datasets
        );

        return datasets;
    }

    private async Task SetCreatedAtUtcAsync(
        params (Dataset Dataset, DateTime CreatedAtUtc)[] values)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        foreach (var (dataset, createdAtUtc) in values)
        {
            var updatedCount = await dbContext.Datasets
                .Where(entity => entity.Id == dataset.Id)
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

    private async Task<GetDatasetsResponse> GetSuccessfulResponseAsync(
        Guid userId,
        int? page = null,
        int? pageSize = null,
        string? search = null,
        bool? readyOnly = null,
        string[]? statuses = null,
        string[]? quality = null,
        string? sort = null,
        string[]? updated = null)
    {
        using var request = CreateGetRequest(
            userId,
            page,
            pageSize,
            search,
            readyOnly,
            statuses,
            quality,
            sort,
            updated
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode
        );

        var result = await response.Content
            .ReadFromJsonAsync<GetDatasetsResponse>(
                JsonOptions,
                CancellationToken
            );

        return Assert.IsType<GetDatasetsResponse>(result);
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnOnlyDatasetsOwnedByCurrentUser()
    {
        var userId = Guid.NewGuid();



        var foreignOwnerId = Guid.NewGuid();

        var datasetA = new Dataset(
            userId,
            "Dataset A"
        );

        var datasetB = new Dataset(
            userId,
            "Dataset B"
        );

        var otherDataset = new Dataset(
            userId,
            "Other dataset"
        );

        var foreignDataset = new Dataset(
            foreignOwnerId,
            "Foreign dataset"
        );

        await AddDataAsync(
            [datasetA, datasetB, otherDataset, foreignDataset]
        );

        var result = await GetSuccessfulResponseAsync(
            userId
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(25, result.PageSize);
        Assert.Equal(3, result.TotalCount);
        Assert.Equal(1, result.TotalPages);

        Assert.Equivalent(
            expected: new[] { datasetA.Id, datasetB.Id, otherDataset.Id },
            actual: result.Items.Select(item => item.Id),
            strict: true
        );

        var itemA = Assert.Single(
            result.Items,
            item => item.Id == datasetA.Id
        );

        Assert.Equal(datasetA.Name, itemA.Name);
        Assert.Null(itemA.CurrentVersion);

        Assert.InRange(
            itemA.CreatedAtUtc,
            datasetA.CreatedAtUtc.AddMilliseconds(-1),
            datasetA.CreatedAtUtc.AddMilliseconds(1)
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnEmptyPage_WhenOwnerHasNoDatasets()
    {
        var userId = Guid.NewGuid();


        var result = await GetSuccessfulResponseAsync(
            userId
        );

        Assert.Empty(result.Items);
        Assert.Equal(1, result.Page);
        Assert.Equal(25, result.PageSize);
        Assert.Equal(0, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnUnauthorized_WhenUserIsNotAuthenticated()
    {
        using var request = CreateGetRequest();

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnUnauthorized_WhenUserIdIsEmpty()
    {
        using var request = CreateGetRequest(Guid.Empty);

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode
        );
    }

    [Theory]
    [InlineData(null, 1, 2, 0)]
    [InlineData("Oldest", 0, 2, 1)]
    [InlineData("NameAscending", 0, 1, 2)]
    [InlineData("NameDescending", 2, 1, 0)]
    public async Task GetDatasets_ShouldReturnDatasetsInRequestedOrder(
        string? sort,
        int first,
        int second,
        int third)
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
            userId,
            "Dataset A",
            "Dataset B",
            "Dataset C"
        );

        var baseDate = new DateTime(
            2026, 8, 20, 10, 0, 0, DateTimeKind.Utc
        );

        await SetCreatedAtUtcAsync(
            (datasets[0], baseDate),
            (datasets[1], baseDate.AddHours(2)),
            (datasets[2], baseDate.AddHours(1))
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            sort: sort
        );

        Assert.Equal(
            new[] { datasets[first].Id, datasets[second].Id, datasets[third].Id },
            result.Items.Select(item => item.Id)
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnDatasetsOrderedById_WhenCreatedAtUtcIsEqual()
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
            userId,
            "Tie breaker A",
            "Tie breaker B"
        );

        var createdAtUtc = new DateTime(
            2026, 8, 20, 12, 0, 0, DateTimeKind.Utc
        );

        await SetCreatedAtUtcAsync(
            (datasets[0], createdAtUtc),
            (datasets[1], createdAtUtc)
        );

        var result = await GetSuccessfulResponseAsync(
            userId
        );

        var expectedIds = datasets
            .Select(dataset => dataset.Id)
            .OrderBy(id => id)
            .ToArray();

        Assert.Equal(
            expectedIds,
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnRequestedPage()
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
            userId,
            "Pagination A",
            "Pagination B",
            "Pagination C",
            "Pagination D",
            "Pagination E"
        );

        var baseDate = new DateTime(
            2026, 8, 20, 10, 0, 0, DateTimeKind.Utc
        );

        await SetCreatedAtUtcAsync(
            (datasets[0], baseDate),
            (datasets[1], baseDate.AddHours(1)),
            (datasets[2], baseDate.AddHours(2)),
            (datasets[3], baseDate.AddHours(3)),
            (datasets[4], baseDate.AddHours(4))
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
            new[]
            {
                datasets[2].Id,
                datasets[1].Id
            },
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(999)]
    public async Task GetDatasets_ShouldReturnFirstPage_WhenPageIsOutOfRange(
        int page)
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
            userId,
            "Page A",
            "Page B",
            "Page C"
        );

        var baseDate = new DateTime(
            2026, 8, 21, 10, 0, 0, DateTimeKind.Utc
        );

        await SetCreatedAtUtcAsync(
            (datasets[0], baseDate),
            (datasets[1], baseDate.AddHours(1)),
            (datasets[2], baseDate.AddHours(2))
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
            new[]
            {
                datasets[2].Id,
                datasets[1].Id
            },
            result.Items.Select(item => item.Id).ToArray()
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnAllDatasets_WhenPageSizeExceedsDatasetCount()
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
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
            expected: datasets.Select(dataset => dataset.Id),
            actual: result.Items.Select(item => item.Id),
            strict: true
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldRespectDefaultPageSize()
    {
        var userId = Guid.NewGuid();

        var names = Enumerable.Range(1, 26)
            .Select(number => $"Dataset {number}")
            .ToArray();

        var datasets = await SeedDatasetsAsync(
            userId,
            names
        );

        var firstPage = await GetSuccessfulResponseAsync(
            userId
        );

        var secondPage = await GetSuccessfulResponseAsync(
            userId,
            page: 2
        );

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
            expected: datasets.Select(dataset => dataset.Id),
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
    public async Task GetDatasets_ShouldNormalizePageSize_WhenPageSizeIsInvalid(
        int pageSize)
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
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

        var item = Assert.Single(result.Items);

        Assert.Equal(datasets[0].Id, item.Id);
    }

    [Fact]
    public async Task GetDatasets_ShouldAcceptMaximumPageSize()
    {
        var userId = Guid.NewGuid();

        var datasets = await SeedDatasetsAsync(
            userId,
            "Maximum page size"
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            pageSize: 100
        );

        Assert.Equal(100, result.PageSize);
        Assert.Equal(1, result.Page);
        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, result.TotalPages);

        var item = Assert.Single(result.Items);

        Assert.Equal(datasets[0].Id, item.Id);
    }

    [Fact]
    public async Task GetDatasets_ShouldSearchNamesIgnoringCaseAndOuterWhitespace()
    {
        var userId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            userId,
            "Monthly Sales",
            "SALES 2026",
            "Inventory"
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            search: "  sAlEs  "
        );

        Assert.Equal(1, result.Page);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
        Assert.Equivalent(
            expected: new[] { datasets[0].Id, datasets[1].Id },
            actual: result.Items.Select(item => item.Id),
            strict: true
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldTreatPercentAndUnderscoreAsLiteralSearchCharacters()
    {
        var userId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            userId,
            "100% Growth",
            "100X Growth",
            "Region_One",
            "RegionXOne"
        );

        var percentResult = await GetSuccessfulResponseAsync(
            userId,
            search: "%"
        );

        var underscoreResult = await GetSuccessfulResponseAsync(
            userId,
            search: "_"
        );

        Assert.Equal(1, percentResult.TotalCount);
        Assert.Equal(datasets[0].Id, Assert.Single(percentResult.Items).Id);

        Assert.Equal(1, underscoreResult.TotalCount);
        Assert.Equal(datasets[2].Id, Assert.Single(underscoreResult.Items).Id);
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnOnlyDatasetsWithReadyCurrentVersion_WhenReadyOnlyIsTrue()
    {
        var userId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            userId,
            "Ready dataset",
            "Pending dataset",
            "Failed dataset",
            "No version",
            "Historical ready version"
        );

        var ready = new DatasetVersion(datasets[0].Id, 1, ImportSourceFormat.Csv, "ready.csv");
        ready.MarkReady("tests/ready.parquet", 120, 4);

        var pending = new DatasetVersion(datasets[1].Id, 1, ImportSourceFormat.Csv, "pending.csv");

        var failed = new DatasetVersion(datasets[2].Id, 1, ImportSourceFormat.Csv, "failed.csv");
        failed.MarkFailed();

        var olderReady = new DatasetVersion(datasets[4].Id, 1, ImportSourceFormat.Csv, "older.csv");
        olderReady.MarkReady("tests/older.parquet", 75, 2);
        var currentPending = new DatasetVersion(datasets[4].Id, 2, ImportSourceFormat.Csv, "current.csv");

        await AddVersionsAndSetCurrentAsync(
            [ready, pending, failed, olderReady, currentPending],
            (datasets[0], ready),
            (datasets[1], pending),
            (datasets[2], failed),
            (datasets[4], currentPending)
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            readyOnly: true
        );

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, result.TotalPages);

        var allDatasets = await GetSuccessfulResponseAsync(
            userId,
            readyOnly: false
        );
        Assert.Equal(5, allDatasets.TotalCount);

        var item = Assert.Single(result.Items);
        Assert.Equal(datasets[0].Id, item.Id);
        Assert.NotNull(item.CurrentVersion);
        Assert.Equal(ready.Id, item.CurrentVersion.Id);
        Assert.Equal(120, item.CurrentVersion.RowCount);
        Assert.Equal(4, item.CurrentVersion.ColumnCount);
        Assert.Equal("CSV", item.SourceFormat);
    }

    [Fact]
    public async Task GetDatasets_ShouldApplySearchAndReadyOnlyTogether()
    {
        var userId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            userId,
            "Sales Ready",
            "Sales Pending",
            "Inventory Ready"
        );

        var salesReady = new DatasetVersion(datasets[0].Id, 1, ImportSourceFormat.Csv, "sales.csv");
        salesReady.MarkReady("tests/sales.parquet", 10, 2);
        var salesPending = new DatasetVersion(datasets[1].Id, 1, ImportSourceFormat.Csv, "pending.csv");
        var inventoryReady = new DatasetVersion(datasets[2].Id, 1, ImportSourceFormat.Csv,  "inventory.csv");
        inventoryReady.MarkReady("tests/inventory.parquet", 5, 3);

        await AddVersionsAndSetCurrentAsync(
            [salesReady, salesPending, inventoryReady],
            (datasets[0], salesReady),
            (datasets[1], salesPending),
            (datasets[2], inventoryReady)
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            search: "sales",
            readyOnly: true
        );

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
        Assert.Equal(datasets[0].Id, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task GetDatasets_ShouldFilterBeforePagination()
    {
        var userId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            userId,
            "Sales oldest",
            "Costs middle",
            "Sales middle",
            "Costs newest",
            "Sales newest"
        );

        var baseDate = new DateTime(
            2026, 8, 24, 10, 0, 0, DateTimeKind.Utc
        );

        await SetCreatedAtUtcAsync(
            (datasets[0], baseDate),
            (datasets[1], baseDate.AddHours(1)),
            (datasets[2], baseDate.AddHours(2)),
            (datasets[3], baseDate.AddHours(3)),
            (datasets[4], baseDate.AddHours(4))
        );

        var excludedByStatus = new DatasetVersion(datasets[2].Id, 1, ImportSourceFormat.Csv, "sales.csv");
        excludedByStatus.MarkReady("sales.parquet", 6, 2);
        await AddVersionsAndSetCurrentAsync([excludedByStatus], (datasets[2], excludedByStatus));

        var result = await GetSuccessfulResponseAsync(
            userId,
            page: 2,
            pageSize: 1,
            search: " SaLeS ",
            statuses: ["Unknown", "Failed"],
            sort: "NameAscending"
        );

        Assert.Equal(2, result.Page);
        Assert.Equal(1, result.PageSize);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.TotalPages);
        Assert.Equal(datasets[0].Id, Assert.Single(result.Items).Id);
    }

    [Theory]
    [InlineData("sort", "999")]
    [InlineData("sort", "LeastIssues")]
    [InlineData("search", "foo\0bar")]
    [InlineData("quality", "999")]
    [InlineData("quality", "HasIssues,NoIssues")]
    [InlineData("status", "1")]
    [InlineData("status", "Ready,Failed")]
    [InlineData("status", "Completed")]
    public async Task GetDatasets_ShouldRejectInvalidListParameters(string parameter, string value)
    {
        using var request = CreateGetRequest(
            Guid.NewGuid(),
            search: parameter == "search" ? value : null,
            statuses: parameter == "status" ? [value] : null,
            quality: parameter == "quality" ? [value] : null,
            sort: parameter == "sort" ? value : null
        );

        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetDatasets_ShouldKeepPublishedVersionReadyWhenLatestImportFails()
    {
        var ownerId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            ownerId,
            "Pending",
            "Importing",
            "Failed",
            "Ready",
            "Unknown"
        );
        var otherDataset = Assert.Single(await SeedDatasetsAsync(Guid.NewGuid(), "Another pending"));

        var pending = new DatasetVersion(datasets[0].Id, 1, ImportSourceFormat.Csv, "pending.csv");
        var importing = new DatasetVersion(datasets[1].Id, 1, ImportSourceFormat.Csv, "importing.csv");
        var failed = new DatasetVersion(datasets[2].Id, 1, ImportSourceFormat.Csv, "failed.csv");
        var ready = new DatasetVersion(datasets[3].Id, 1, ImportSourceFormat.Csv, "ready.csv");
        var failedUpdate = new DatasetVersion(datasets[3].Id, 2, ImportSourceFormat.Csv, "update.csv");
        var foreign = new DatasetVersion(otherDataset.Id, 1, ImportSourceFormat.Csv, "foreign.csv");
        ready.MarkReady("ready.parquet", 12, 3);
        failed.MarkFailed();
        failedUpdate.MarkFailed();

        await AddVersionsAndSetCurrentAsync(
            [pending, importing, failed, ready, failedUpdate, foreign],
            (datasets[3], ready)
        );

        var pendingJob = CsvTestData.CreateJob(ImportSourceFormat.Csv, pending.Id, "pending.csv", "pending.csv");
        var runningJob = CsvTestData.CreateJob(ImportSourceFormat.Csv, importing.Id, "importing.csv", "importing.csv");
        var failedJob = CsvTestData.CreateJob(ImportSourceFormat.Csv, failed.Id, "failed.csv", "failed.csv");
        var originalJob = CsvTestData.CreateJob(ImportSourceFormat.Csv, ready.Id, "ready.csv", "ready.csv");
        var newerJob = CsvTestData.CreateJob(ImportSourceFormat.Csv, failedUpdate.Id, "update.csv", "update.csv");
        var foreignJob = CsvTestData.CreateJob(ImportSourceFormat.Csv, foreign.Id, "foreign.csv", "foreign.csv");
        failedJob.MarkFailed("Invalid CSV.");
        newerJob.MarkFailed("Invalid CSV.");

        await using var scope = _fixture.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        dbContext.ImportJobs.AddRange(
            pendingJob,
            runningJob,
            failedJob,
            originalJob,
            newerJob,
            foreignJob
        );
        await dbContext.SaveChangesAsync(CancellationToken);
        await dbContext.ImportJobs.Where(job => job.Id == runningJob.Id || job.Id == originalJob.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                job => job.Status,
                job => job.Id == runningJob.Id ? ImportJobStatus.Running : ImportJobStatus.Completed
            ), CancellationToken);
        await dbContext.ImportJobs.Where(job => job.Id == originalJob.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                job => job.CreatedAtUtc, newerJob.CreatedAtUtc.AddMinutes(-1)
            ), CancellationToken);

        var result = await GetSuccessfulResponseAsync(ownerId);
        var byId = result.Items.ToDictionary(item => item.Id);

        Assert.Equal(5, result.TotalCount);
        Assert.Equal(DatasetReadiness.Pending, byId[datasets[0].Id].Status);
        Assert.Equal(ImportJobStatus.Pending, byId[datasets[0].Id].LatestImportStatus);
        Assert.Equal(DatasetReadiness.Importing, byId[datasets[1].Id].Status);
        Assert.Equal(ImportJobStatus.Running, byId[datasets[1].Id].LatestImportStatus);
        Assert.Equal(DatasetReadiness.Failed, byId[datasets[2].Id].Status);
        Assert.Equal(ImportJobStatus.Failed, byId[datasets[2].Id].LatestImportStatus);
        Assert.Equal(DatasetReadiness.Unknown, byId[datasets[4].Id].Status);
        Assert.Null(byId[datasets[4].Id].LatestImportStatus);

        Assert.Equal("CSV", byId[datasets[0].Id].SourceFormat);
        Assert.Equal("CSV", byId[datasets[1].Id].SourceFormat);
        Assert.Equal("CSV", byId[datasets[2].Id].SourceFormat);
        Assert.Null(byId[datasets[4].Id].SourceFormat);

        var item = byId[datasets[3].Id];
        Assert.Equal(DatasetReadiness.Ready, item.Status);
        Assert.Equal(ImportJobStatus.Failed, item.LatestImportStatus);
        Assert.Equal("CSV", item.SourceFormat);
        Assert.Equal("Original", item.DatasetType);
        Assert.Equal(ready.Id, item.CurrentVersion?.Id);
        Assert.Equal(12, item.CurrentVersion?.RowCount);
        Assert.Equal(3, item.CurrentVersion?.ColumnCount);

        var filtered = await GetSuccessfulResponseAsync(
            ownerId,
            statuses: ["Pending", "Failed"]
        );
        Assert.Equal(2, filtered.TotalCount);
        Assert.DoesNotContain(filtered.Items, entry => entry.Id == otherDataset.Id);
        Assert.Contains(filtered.Items, entry => entry.Id == datasets[0].Id);
        Assert.Contains(filtered.Items, entry => entry.Id == datasets[2].Id);

        var readyOnly = await GetSuccessfulResponseAsync(
            ownerId,
            readyOnly: true,
            statuses: ["Ready", "Failed"]
        );
        Assert.Equal(item, Assert.Single(readyOnly.Items));
        Assert.Equal(1, readyOnly.TotalCount);
    }

    [Theory]
    [InlineData("MostRows", true)]
    [InlineData("FewestRows", false)]
    public async Task GetDatasets_ShouldSortByRowsBeforePagination_WithUnknownRowsLast(
        string sort,
        bool descending)
    {
        var ownerId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(ownerId, "Few rows", "Many rows", "Same rows", "No version");

        var few = new DatasetVersion(datasets[0].Id, 1, ImportSourceFormat.Csv, "few.csv");
        var many = new DatasetVersion(datasets[1].Id, 1, ImportSourceFormat.Csv, "many.csv");
        var same = new DatasetVersion(datasets[2].Id, 1, ImportSourceFormat.Csv, "same.csv");
        few.MarkReady("few.parquet", 1, 1);
        many.MarkReady("many.parquet", 10, 1);
        same.MarkReady("same.parquet", 10, 1);
        await AddVersionsAndSetCurrentAsync(
            [few, many, same],
            (datasets[0], few),
            (datasets[1], many),
            (datasets[2], same)
        );

        var tied = new[] { datasets[1].Id, datasets[2].Id }.Order().ToArray();
        Guid[] expected = descending
            ? [.. tied, datasets[0].Id, datasets[3].Id]
            : [datasets[0].Id, .. tied, datasets[3].Id];

        var firstPage = await GetSuccessfulResponseAsync(ownerId, pageSize: 2, sort: sort);
        var secondPage = await GetSuccessfulResponseAsync(ownerId, page: 2, pageSize: 2, sort: sort);

        Assert.Equal(4, firstPage.TotalCount);
        Assert.Equal(2, secondPage.Page);
        Assert.Equal(2, secondPage.TotalPages);
        Assert.Equal(expected, firstPage.Items.Concat(secondPage.Items).Select(item => item.Id));
        Assert.Null(secondPage.Items[^1].CurrentVersion);
    }

    [Fact]
    public async Task GetDatasets_ShouldFilterAndSortQualityOfCurrentReadyVersions()
    {
        var ownerId = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(
            ownerId,
            "Sales many issues",
            "Sales few issues",
            "Sales same issues",
            "Sales clean",
            "Sales legacy",
            "Sales pending",
            "Inventory"
        );

        var old = new DatasetVersion(datasets[0].Id, 1, ImportSourceFormat.Csv, "old.csv");
        var many = new DatasetVersion(datasets[0].Id, 2, ImportSourceFormat.Csv, "many.csv");
        var few = new DatasetVersion(datasets[1].Id, 1, ImportSourceFormat.Csv, "few.csv");
        var same = new DatasetVersion(datasets[2].Id, 1, ImportSourceFormat.Csv, "same.csv");
        var clean = new DatasetVersion(datasets[3].Id, 1, ImportSourceFormat.Csv, "clean.csv");
        var legacy = new DatasetVersion(datasets[4].Id, 1, ImportSourceFormat.Csv, "legacy.csv");
        var inventory = new DatasetVersion(datasets[6].Id, 1, ImportSourceFormat.Csv, "inventory.csv");

        old.MarkReady("old.parquet", 200, 10, qualityIssueCount: 9);
        many.MarkReady("many.parquet", 300, 10, qualityIssueCount: 3);
        few.MarkReady("few.parquet", 100, 4, qualityIssueCount: 1);
        same.MarkReady("same.parquet", 100, 4, qualityIssueCount: 1);
        clean.MarkReady("clean.parquet", 100, 4, qualityIssueCount: 0);
        legacy.MarkReady("legacy.parquet", 100, 4);
        inventory.MarkReady("inventory.parquet", 500, 10, qualityIssueCount: 8);

        await AddVersionsAndSetCurrentAsync(
            [old, many, few, same, clean, legacy, inventory],
            (datasets[0], many),
            (datasets[1], few),
            (datasets[2], same),
            (datasets[3], clean),
            (datasets[4], legacy),
            (datasets[6], inventory)
        );

        var firstPage = await GetSuccessfulResponseAsync(
            ownerId,
            pageSize: 2,
            search: "saLes",
            statuses: ["Ready", "Unknown"],
            quality: ["HasIssues", "NoIssues"],
            sort: "MostIssues"
        );
        var secondPage = await GetSuccessfulResponseAsync(
            ownerId,
            page: 2,
            pageSize: 2,
            search: "sales",
            statuses: ["Ready", "Unknown"],
            quality: ["HasIssues", "NoIssues"],
            sort: "MostIssues"
        );

        var tied = new[] { datasets[1].Id, datasets[2].Id }.Order().ToArray();
        Assert.Equal(4, firstPage.TotalCount);
        Assert.Equal(2, secondPage.Page);
        Assert.Equal(
            new[] { datasets[0].Id, tied[0], tied[1], datasets[3].Id },
            firstPage.Items.Concat(secondPage.Items).Select(item => item.Id)
        );
        Assert.Equal(many.Id, firstPage.Items[0].CurrentVersion?.Id);
        Assert.Equal(3, firstPage.Items[0].QualityIssueCount);
        Assert.Equal(0, secondPage.Items[1].QualityIssueCount);

        var notAssessed = await GetSuccessfulResponseAsync(
            ownerId,
            quality: ["NotAssessed"]
        );
        Assert.Equal(datasets[4].Id, Assert.Single(notAssessed.Items).Id);
        Assert.Null(notAssessed.Items[0].QualityIssueCount);

        var unfiltered = await GetSuccessfulResponseAsync(ownerId, sort: "MostIssues");
        Assert.All(unfiltered.Items.TakeLast(2), item => Assert.Null(item.QualityIssueCount));
        Assert.Equal(
            new[] { datasets[4].Id, datasets[5].Id }.Order(),
            unfiltered.Items.TakeLast(2).Select(item => item.Id)
        );
    }

    [Fact]
    public async Task GetDatasets_ShouldReturnEmptyPage_WhenNoDatasetsMatchSearch()
    {
        var userId = Guid.NewGuid();
        var _ = await SeedDatasetsAsync(
            userId,
            "Sales",
            "Inventory"
        );

        var result = await GetSuccessfulResponseAsync(
            userId,
            search: "missing"
        );

        Assert.Empty(result.Items);
        Assert.Equal(1, result.Page);
        Assert.Equal(25, result.PageSize);
        Assert.Equal(0, result.TotalCount);
        Assert.Equal(1, result.TotalPages);
    }

    [Fact]
    public async Task GetDatasets_FiltersByUpdatedAndSortsBeforePaging()
    {
        var owner = Guid.NewGuid();
        var datasets = await SeedDatasetsAsync(owner, "Sales recent", "Sales older", "Sales unknown", "Expenses");
        var now = DateTime.UtcNow;
        DateTime?[] updates = [now.AddDays(-1), now.AddDays(-14), null, now.AddDays(-1)];

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        for (var index = 0; index < datasets.Length; index++)
        {
            var id = datasets[index].Id;
            var date = updates[index];
            await db.Datasets.Where(dataset => dataset.Id == id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(dataset => dataset.LastUpdatedAtUtc, date),
                    CancellationToken);
        }

        var page = await GetSuccessfulResponseAsync(
            owner,
            page: 2,
            pageSize: 1,
            search: "SALES",
            sort: "LastUpdated",
            updated: ["Last7Days", "Days8To30"]
        );

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.Page);
        var item = Assert.Single(page.Items);
        Assert.Equal(datasets[1].Id, item.Id);
        Assert.InRange(
            item.LastUpdatedAtUtc!.Value,
            updates[1]!.Value.AddMilliseconds(-1),
            updates[1]!.Value.AddMilliseconds(1)
        );
    }
}
