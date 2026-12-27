using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnalyticDashboard.Api.Contracts.Dashboards;
using AnalyticDashboard.Api.Contracts.Widgets;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AnalyticDashboard.IntegrationTests.Import;

namespace AnalyticDashboard.IntegrationTests.Widgets;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class GetWidgetDataEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetWidgetDataEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string url,
        Guid? userId = null)
    {
        var request = new HttpRequestMessage(
            method,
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

    private static HttpRequestMessage CreateJsonRequest<T>(
        HttpMethod method,
        string url,
        T body,
        Guid? userId = null)
    {
        var request = CreateRequest(
            method,
            url,
            userId
        );

        request.Content = JsonContent.Create(body);

        return request;
    }

    private static async Task<Guid> ReadIdAsync(
        HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(
                CancellationToken
            )
        );

        return document.RootElement
            .GetProperty("id")
            .GetGuid();
    }

    private async Task DeleteStorageObjectsAsync(
        params string?[] storageKeys)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var fileStorage = scope.ServiceProvider
            .GetRequiredService<IFileStorage>();

        foreach (var storageKey in storageKeys)
        {
            if (storageKey is null)
            {
                continue;
            }

            var exists = await fileStorage.ExistsAsync(
                storageKey,
                CancellationToken
            );

            if (!exists)
            {
                continue;
            }

            await fileStorage.DeleteAsync(
                storageKey,
                CancellationToken
            );
        }
    }

    [Fact]
    public async Task GetWidgetData_ShouldReturnAggregatedData_WhenWidgetConfigurationIsValid()
    {
        var userId = Guid.NewGuid();

        var resourceOwnerId = userId;


        string? sourceStorageKey = null;
        string? resultStorageKey = null;

        try
        {
            var importResult = await CsvTestData.ConfirmAsync(
                _fixture.Client,
                userId,
                """
                Country,Amount
                Poland,10
                Germany,20
                Poland,30
                """,
                ["VARCHAR", "BIGINT"],
                CancellationToken
            );

            var datasetId = importResult.DatasetId;
            var datasetVersionId = importResult.DatasetVersionId;
            var importJobId = importResult.ImportJobId;

            await using (var scope = _fixture.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<AppDbContext>();

                var importJob = await dbContext.ImportJobs
                    .AsNoTracking()
                    .SingleAsync(
                        job =>
                            job.Id == importJobId,
                        CancellationToken
                    );

                sourceStorageKey = importJob.SourceStorageKey;
            }

            await using (var scope = _fixture.Services.CreateAsyncScope())
            {
                var processor = scope.ServiceProvider
                    .GetRequiredService<ImportJobProcessor>();

                var processed = await processor.ProcessNextAsync(
                    CancellationToken
                );

                Assert.True(
                    processed
                );
            }

            await using (var scope = _fixture.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<AppDbContext>();

                var version = await dbContext.DatasetVersions
                    .AsNoTracking()
                    .SingleAsync(
                        entity =>
                            entity.Id == datasetVersionId,
                        CancellationToken
                    );

                Assert.Equal(
                    DatasetVersionStatus.Ready,
                    version.Status
                );

                Assert.NotNull(
                    version.StorageKey
                );

                resultStorageKey = version.StorageKey;
            }

            using var createDashboardRequest = CreateJsonRequest(
                HttpMethod.Post,
                $"/dashboards",
                new CreateDashboardRequest(
                    "Sales dashboard"
                ),
                userId
            );

            using var createDashboardResponse = await _fixture.Client.SendAsync(
                createDashboardRequest,
                CancellationToken
            );

            Assert.Equal(
                HttpStatusCode.Created,
                createDashboardResponse.StatusCode
            );

            var dashboardId = await ReadIdAsync(
                createDashboardResponse
            );

            var widgetType = Enum.GetValues<WidgetType>().First();

            var widgetId = Guid.NewGuid();

            using var createWidgetRequest = CreateJsonRequest(
                HttpMethod.Put,
                $"/dashboards/{dashboardId}/widgets",
                new UpdateDashboardWidgetsRequest(
                [
                    new DashboardWidgetUpdateRequest(
                        widgetId,
                        datasetId,
                        widgetType,
                        "Sales by country",
                        "Country",
                        "Amount",
                        "Sum",
                        new WidgetLayoutRequest(0, 0, 12, 20)
                    )
                ], 0),
                userId
            );

            using var createWidgetResponse = await _fixture.Client.SendAsync(
                createWidgetRequest,
                CancellationToken
            );

            Assert.Equal(HttpStatusCode.OK, createWidgetResponse.StatusCode);

            Assert.Equal(
                HttpStatusCode.OK,
                createWidgetResponse.StatusCode
            );

            using var getWidgetsRequest = CreateRequest(
                HttpMethod.Get,
                $"/dashboards/{dashboardId}/widgets",
                userId
            );

            using var getWidgetsResponse = await _fixture.Client.SendAsync(
                getWidgetsRequest,
                CancellationToken
            );

            Assert.Equal(
                HttpStatusCode.OK,
                getWidgetsResponse.StatusCode
            );

            using var widgetsDocument = JsonDocument.Parse(
                await getWidgetsResponse.Content
                    .ReadAsStringAsync(
                        CancellationToken
                    )
            );

            var savedWidget = widgetsDocument.RootElement
                .EnumerateArray()
                .Single(widget =>
                    widget.GetProperty("id").GetGuid() == widgetId
                );

            var layout = savedWidget.GetProperty("layout");

            Assert.Equal(0, layout.GetProperty("x").GetInt32());

            Assert.Equal(0, layout.GetProperty("y").GetInt32());

            Assert.Equal(12, layout.GetProperty("width").GetInt32());

            Assert.Equal(20, layout.GetProperty("height").GetInt32());

            using var getDataRequest = CreateRequest(
                HttpMethod.Get,
                $"/dashboards/{dashboardId}/widgets/{widgetId}/data",
                userId
            );

            using var getDataResponse = await _fixture.Client.SendAsync(
                getDataRequest,
                CancellationToken
            );

            Assert.Equal(
                HttpStatusCode.OK,
                getDataResponse.StatusCode
            );

            using var dataDocument = JsonDocument.Parse(
                await getDataResponse.Content
                    .ReadAsStringAsync(
                        CancellationToken
                    )
            );

            var root = dataDocument.RootElement;

            Assert.Equal(
                widgetId,
                root.GetProperty("widgetId").GetGuid()
            );

            Assert.Equal(
                "Sales by country",
                root.GetProperty("title").GetString()
            );

            var items = root.GetProperty("items").EnumerateArray().ToArray();

            Assert.Equal(
                2,
                items.Length
            );

            var poland = items.Single(item =>
                item.GetProperty("label").GetString() == "Poland"
            );

            var germany = items.Single(item =>
                item.GetProperty("label").GetString() == "Germany"
            );

            Assert.Equal(
                40d,
                poland.GetProperty("value").GetDouble()
            );

            Assert.Equal(
                20d,
                germany.GetProperty("value").GetDouble()
            );
        }
        finally
        {
            await DeleteStorageObjectsAsync(
                sourceStorageKey,
                resultStorageKey
            );
        }
    }
}
