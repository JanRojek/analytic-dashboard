using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class GetDashboardByIdEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetDashboardByIdEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateGetRequest(
        Guid dashboardId,
        Guid? userId = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/dashboards/{dashboardId}"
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

    private async Task AddDashboardAsync(
        Dashboard dashboard)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        dbContext.Dashboards.Add(dashboard);

        await dbContext.SaveChangesAsync(CancellationToken);
        await dbContext.Entry(dashboard).ReloadAsync(CancellationToken);
    }

    [Fact]
    public async Task GetDashboardById_ShouldReturnAllDashboardFields()
    {
        var ownerId = Guid.NewGuid();
        var resourceOwnerId = ownerId;
        var dashboard = new Dashboard(resourceOwnerId, "Dashboard details");
        dashboard.AdvanceRevision();
        var dataset = new Dataset(ownerId, "Sales");
        var secondDataset = new Dataset(ownerId, "Expenses");
        var unknownDataset = new Dataset(ownerId, "Unknown");
        var foreignDataset = new Dataset(Guid.NewGuid(), "Private");
        var widgets = new[]
        {
            dataset,
            dataset,
            secondDataset,
            dataset,
            dataset,
            foreignDataset,
            unknownDataset
        }
        .Select((source, index) => new Widget(
            dashboard.Id, source.Id, WidgetType.BarChart, "Revenue", "Country", "Amount",
            AggregationType.Sum, new WidgetLayout(0, 20 * index, 12, 20)
        ))
        .ToArray();
        widgets[3].DetachDataset();
        widgets[4].DetachDataset();
        widgets[4].MarkDeleted();

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(
            dashboard,
            dataset,
            secondDataset,
            foreignDataset,
            unknownDataset
        );

        db.Widgets.AddRange(widgets);
        await db.SaveChangesAsync(CancellationToken);

        var readyVersion = new DatasetVersion(
            dataset.Id,
            1,
            ImportSourceFormat.Tsv,
            "sales.tsv"
        );

        readyVersion.MarkReady("sales.parquet", 100, 4);

        var failedVersion = new DatasetVersion(
            secondDataset.Id,
            1,
            ImportSourceFormat.Csv,
            "expenses.csv"
        );

        failedVersion.MarkFailed();

        db.DatasetVersions.AddRange(readyVersion, failedVersion);
        await db.SaveChangesAsync(CancellationToken);

        dataset.PublishVersion(readyVersion.Id);

        var failedJob = CsvTestData.CreateJob(
            ImportSourceFormat.Csv,
            failedVersion.Id,
            "expenses.csv",
            "expenses.csv"
        );

        failedJob.MarkFailed("Invalid CSV.");

        db.ImportJobs.Add(failedJob);

        await db.SaveChangesAsync(CancellationToken);
        await db.Entry(dashboard).ReloadAsync(CancellationToken);

        using var request = CreateGetRequest(dashboard.Id, ownerId);
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal(7, body.EnumerateObject().Count());
        Assert.Equal(dashboard.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(dashboard.Name, body.GetProperty("name").GetString());
        Assert.Equal(dashboard.Revision, body.GetProperty("revision").GetInt64());
        Assert.Equal(dashboard.CreatedAtUtc, body.GetProperty("createdAtUtc").GetDateTime());
        Assert.Equal(dashboard.LastUpdatedAtUtc, body.GetProperty("lastUpdatedAtUtc").GetDateTime());
        Assert.Equal(6, body.GetProperty("widgetCount").GetInt32());

        var sources = body.GetProperty("datasets")
            .EnumerateArray()
            .ToArray();

        Assert.Equal(
            new[] { secondDataset.Id, dataset.Id, unknownDataset.Id },
            sources.Select(item => item.GetProperty("id").GetGuid())
        );

        Assert.Equal(
            new[] { secondDataset.Name, dataset.Name, unknownDataset.Name },
            sources.Select(item => item.GetProperty("name").GetString())
        );

        Assert.All(sources, item =>
        {
            Assert.Equal("Original", item.GetProperty("datasetType").GetString());
        });

        Assert.Equal("CSV", sources[0].GetProperty("sourceFormat").GetString());
        Assert.Equal("TSV", sources[1].GetProperty("sourceFormat").GetString());
        Assert.Equal(JsonValueKind.Null, sources[2].GetProperty("sourceFormat").ValueKind);
    }

    [Fact]
    public async Task GetDashboardById_ShouldReturnNotFound_WhenDashboardBelongsToDifferentUser()
    {
        var resourceOwnerId = TestAuthHandler.User2Id;

        var dashboard = new Dashboard(
            resourceOwnerId,
            "User2 dashboard"
        );

        await AddDashboardAsync(
            dashboard
        );

        using var request = CreateGetRequest(
            dashboard.Id,
            TestAuthHandler.User1Id
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode
        );
    }
}
