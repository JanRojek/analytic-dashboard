using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using AnalyticDashboard.Api.Contracts.Widgets;
using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Widgets;

public sealed class UpdateDashboardWidgetsEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    private sealed record SeededDashboard(
        Guid DashboardId,
        Guid DatasetId,
        Guid AlternateDatasetId,
        Guid FirstWidgetId,
        Guid SecondWidgetId
    );

    private sealed record WidgetSnapshot(
        Guid Id,
        Guid DashboardId,
        Guid? DatasetId,
        WidgetType Type,
        string Title,
        string GroupByColumn,
        string MeasureColumn,
        AggregationType Aggregation,
        int X,
        int Y,
        int Width,
        int Height,
        DateTime CreatedAtUtc
    );

    public UpdateDashboardWidgetsEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreatePutRequest<T>(
        Guid dashboardId,
        T body,
        Guid userId)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/dashboards/{dashboardId}/widgets"
        )
        {
            Content = JsonContent.Create(body)
        };

        request.Headers.Add(
            TestAuthHandler.UserIdHeader,
            userId.ToString()
        );

        return request;
    }

    private static DashboardWidgetUpdateRequest CreateUpdate(
        Guid widgetId,
        Guid? datasetId,
        string? title,
        WidgetLayoutRequest? layout,
        WidgetType? type = null,
        string? groupByColumn = "Country",
        string? measureColumn = "Amount",
        AggregationType? aggregation = null)
    {
        return new DashboardWidgetUpdateRequest(
            widgetId,
            datasetId,
            type ?? Enum.GetValues<WidgetType>()[0],
            title,
            groupByColumn,
            measureColumn,
            (aggregation ?? Enum.GetValues<AggregationType>()[0]).ToString(),
            layout
        );
    }

    private static UpdateDashboardWidgetsRequest ValidUpdateRequest(
        SeededDashboard dashboard)
    {
        return new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "First updated",
                    new WidgetLayoutRequest(0, 30, 12, 20)
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.DatasetId,
                    "Second updated",
                    new WidgetLayoutRequest(12, 30, 12, 20)
                )
            ],
            0
        );
    }

    private static async Task<long> ReadResponseRevisionAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        return json.GetProperty("revision").GetInt64();
    }

    private async Task<long> ReadDashboardRevisionAsync(Guid dashboardId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await dbContext.Dashboards
            .Where(dashboard => dashboard.Id == dashboardId)
            .Select(dashboard => dashboard.Revision)
            .SingleAsync(CancellationToken);
    }

    private async Task<SeededDashboard> SeedDashboardAsync(
        Guid ownerId)
    {
        var resourceOwnerId = ownerId;
        var dashboard = new Dashboard(resourceOwnerId, "Widget update test dashboard");
        var dataset = new Dataset(resourceOwnerId, "Original dataset");
        var alternateDataset = new Dataset(resourceOwnerId, "Alternate dataset");

        var originalType = Enum.GetValues<WidgetType>()[0];
        var originalAggregation = Enum.GetValues<AggregationType>()[0];

        var firstWidget = new Widget(
            dashboard.Id,
            dataset.Id,
            originalType,
            "First widget",
            "Country",
            "Amount",
            originalAggregation,
            new WidgetLayout(0, 0, 12, 20)
        );

        var secondWidget = new Widget(
            dashboard.Id,
            dataset.Id,
            originalType,
            "Second widget",
            "Country",
            "Amount",
            originalAggregation,
            new WidgetLayout(12, 0, 12, 20)
        );

        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        dbContext.AddRange(dashboard,
            dataset,
            alternateDataset,
            firstWidget,
            secondWidget
        );

        await dbContext.SaveChangesAsync(CancellationToken);

        return new SeededDashboard(
            dashboard.Id,
            dataset.Id,
            alternateDataset.Id,
            firstWidget.Id,
            secondWidget.Id
        );
    }

    private async Task<Dictionary<Guid, WidgetSnapshot>> ReadSnapshotsAsync(
        Guid dashboardId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var widgets = await dbContext.Widgets
            .AsNoTracking()
            .Where(widget => widget.DashboardId == dashboardId)
            .ToListAsync(CancellationToken);

        return widgets.ToDictionary(
            widget => widget.Id,
            widget => new WidgetSnapshot(
                widget.Id,
                widget.DashboardId,
                widget.DatasetId,
                widget.Type,
                widget.Title,
                widget.GroupByColumn,
                widget.MeasureColumn,
                widget.Aggregation,
                widget.Layout.X,
                widget.Layout.Y,
                widget.Layout.Width,
                widget.Layout.Height,
                widget.CreatedAtUtc
            )
        );
    }

    private async Task AssertUnchangedAsync(
        Guid dashboardId,
        IReadOnlyDictionary<Guid, WidgetSnapshot> before)
    {
        var after = await ReadSnapshotsAsync(dashboardId);
        Assert.Equal(before.Count, after.Count);

        foreach (var (widgetId, expected) in before)
        {
            Assert.True(after.TryGetValue(widgetId, out var actual));
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldPersistConfigurationAndLayout_WhenRequestIsValid()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var updatedType = Enum.GetValues<WidgetType>()[^1];
        var updatedAggregation = Enum.GetValues<AggregationType>()[^1];

        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.AlternateDatasetId,
                    "  Revenue by region  ",
                    new WidgetLayoutRequest(0, 30, 14, 25),
                    type: updatedType,
                    groupByColumn: "Region",
                    measureColumn: "Revenue",
                    aggregation: updatedAggregation
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.AlternateDatasetId,
                    "Orders by product",
                    new WidgetLayoutRequest(14, 30, 10, 25),
                    type: updatedType,
                    groupByColumn: "Product",
                    measureColumn: "Orders",
                    aggregation: updatedAggregation
                )
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadResponseRevisionAsync(response));
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        var saved = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.Equal(2, saved.Count);

        var first = saved[dashboard.FirstWidgetId];
        Assert.Equal(dashboard.AlternateDatasetId, first.DatasetId);
        Assert.Equal(updatedType, first.Type);
        Assert.Equal("Revenue by region", first.Title);
        Assert.Equal("Region", first.GroupByColumn);
        Assert.Equal("Revenue", first.MeasureColumn);
        Assert.Equal(updatedAggregation, first.Aggregation);
        Assert.Equal((0, 30, 14, 25), (first.X, first.Y, first.Width, first.Height));
        Assert.Equal(before[dashboard.FirstWidgetId].CreatedAtUtc, first.CreatedAtUtc);
        Assert.Equal(before[dashboard.FirstWidgetId].DashboardId, first.DashboardId);

        var second = saved[dashboard.SecondWidgetId];
        Assert.Equal(dashboard.AlternateDatasetId, second.DatasetId);
        Assert.Equal(updatedType, second.Type);
        Assert.Equal("Orders by product", second.Title);
        Assert.Equal("Product", second.GroupByColumn);
        Assert.Equal("Orders", second.MeasureColumn);
        Assert.Equal(updatedAggregation, second.Aggregation);
        Assert.Equal((14, 30, 10, 25), (second.X, second.Y, second.Width, second.Height));
        Assert.Equal(before[dashboard.SecondWidgetId].CreatedAtUtc, second.CreatedAtUtc);
        Assert.Equal(before[dashboard.SecondWidgetId].DashboardId, second.DashboardId);
    }

    [Theory]
    [InlineData("long-title")]
    [InlineData("nul-title")]
    [InlineData("nul-group")]
    [InlineData("nul-measure")]
    public async Task UpdateDashboardWidgets_ShouldReturnBadRequest_AndPreserveAllWidgets_WhenOneConfigurationIsInvalid(
        string scenario)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var update = CreateUpdate(dashboard.SecondWidgetId, dashboard.AlternateDatasetId, "Revenue",
            new WidgetLayoutRequest(12, 30, 12, 20));
        var invalidUpdate = scenario switch
        {
            "long-title" => update with { Title = new string('X', Widget.MaxTitleLength + 1) },
            "nul-title" => update with { Title = "Net\0revenue" },
            "nul-group" => update with { GroupByColumn = "Re\0gion" },
            "nul-measure" => update with { MeasureColumn = "Tot\0al" },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.AlternateDatasetId,
                    "This change must not be saved",
                    new WidgetLayoutRequest(0, 30, 12, 20)
                ),
                invalidUpdate
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnConflict_AndPreserveAllWidgets_WhenLayoutsOverlap()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.AlternateDatasetId,
                    "First changed",
                    new WidgetLayoutRequest(0, 30, 12, 20)
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.AlternateDatasetId,
                    "Second changed",
                    new WidgetLayoutRequest(6, 30, 12, 20)
                )
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Theory]
    [InlineData("NewNull")]
    [InlineData("NewEmpty")]
    [InlineData("ConnectedNull")]
    [InlineData("Reconnect")]
    [InlineData("GroupBy")]
    [InlineData("Measure")]
    [InlineData("Aggregation")]
    [InlineData("Type")]
    [InlineData("InvalidTitle")]
    public async Task UpdateDashboardWidgets_ShouldRejectInvalidDetachedTransition_AndPreserveWholeDashboard(
        string scenario)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        if (scenario != "ConnectedNull")
        {
            await DetachFirstWidgetAsync(dashboard.FirstWidgetId);
        }

        var before = await ReadSnapshotsAsync(dashboard.DashboardId);
        var first = CreateUpdate(
            dashboard.FirstWidgetId,
            null,
            "Changed title",
            new WidgetLayoutRequest(
                0,
                30,
                12,
                20
            )
        );
        first = scenario switch
        {
            "NewNull" => first with { WidgetId = Guid.NewGuid() },
            "NewEmpty" => first with
            {
                WidgetId = Guid.NewGuid(),
                DatasetId = Guid.Empty
            },
            "Reconnect" => first with { DatasetId = dashboard.AlternateDatasetId },
            "GroupBy" => first with { GroupByColumn = "Other" },
            "Measure" => first with { MeasureColumn = "Revenue" },
            "Aggregation" => first with { Aggregation = AggregationType.Average.ToString() },
            "Type" => first with { Type = WidgetType.PieChart },
            "InvalidTitle" => first with { Title = new string('a', Widget.MaxTitleLength + 1) },
            _ => first
        };
        var body = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.DatasetId,
                    "Must not be persisted",
                    new WidgetLayoutRequest(
                        12,
                        30,
                        12,
                        20
                    )
                ),
                first
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            body,
            userId
        );
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldRoundTripDetachedWidget_AndPersistTitleAndLayout()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        await DetachFirstWidgetAsync(dashboard.FirstWidgetId);

        var before = await ReadSnapshotsAsync(dashboard.DashboardId);
        using var getRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/dashboards/{dashboard.DashboardId}/widgets"
        );
        getRequest.Headers.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        using var getResponse = await _fixture.Client.SendAsync(getRequest, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var widgets = await getResponse.Content.ReadFromJsonAsync<JsonArray>(CancellationToken);
        Assert.NotNull(widgets);

        foreach (var item in widgets)
        {
            var widget = item!.AsObject();
            widget["widgetId"] = widget["id"]!.DeepClone();
            widget.Remove("id");

            if (widget["widgetId"]!.GetValue<Guid>() == dashboard.FirstWidgetId)
            {
                Assert.Null(widget["datasetId"]);
                widget["title"] = "Renamed detached chart";
                widget["layout"] = JsonSerializer.SerializeToNode(new
                {
                    x = 0,
                    y = 30,
                    width = 12,
                    height = 20
                });
            }
        }

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new
            {
                widgets,
                expectedRevision = 0L
            },
            userId
        );
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadResponseRevisionAsync(response));
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        var after = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before[dashboard.SecondWidgetId], after[dashboard.SecondWidgetId]);
        Assert.Equal(
            before[dashboard.FirstWidgetId] with
            {
                Title = "Renamed detached chart",
                X = 0,
                Y = 30,
                Width = 12,
                Height = 20
            },
            after[dashboard.FirstWidgetId]
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateDashboardWidgets_ShouldRequireDatasetIdProperty_WhileAllowingExplicitNull(
        bool omitDatasetId)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        await DetachFirstWidgetAsync(dashboard.FirstWidgetId);

        var before = await ReadSnapshotsAsync(dashboard.DashboardId);
        var body = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    null,
                    "First widget",
                    new WidgetLayoutRequest(
                        0,
                        0,
                        12,
                        20
                    )
                )
            ],
            0
        );
        var json = JsonSerializer.SerializeToNode(
            body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        )!;

        if (omitDatasetId)
        {
            json["widgets"]![0]!.AsObject().Remove("datasetId");
        }

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            json,
            userId
        );
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(omitDatasetId ? HttpStatusCode.BadRequest : HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(omitDatasetId ? 0L : 1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        if (omitDatasetId)
        {
            await AssertUnchangedAsync(dashboard.DashboardId, before);
        }
        else
        {
            var after = await ReadSnapshotsAsync(dashboard.DashboardId);
            Assert.Equal(before[dashboard.FirstWidgetId], Assert.Single(after).Value);
        }
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldDeleteDetachedWidget_WhenOmitted()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        await DetachFirstWidgetAsync(dashboard.FirstWidgetId);
        var body = new UpdateDashboardWidgetsRequest(
            [ValidUpdateRequest(dashboard).Widgets![1]],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            body,
            userId
        );
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        var after = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.False(after.ContainsKey(dashboard.FirstWidgetId));
        Assert.Equal(dashboard.SecondWidgetId, Assert.Single(after).Key);
    }

    private async Task DetachFirstWidgetAsync(Guid widgetId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var widget = await context.Widgets.SingleAsync(
            item => item.Id == widgetId,
            CancellationToken
        );

        widget.DetachDataset();
        await context.SaveChangesAsync(CancellationToken);
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Unknown")]
    [InlineData("Duplicate")]
    public async Task UpdateDashboardWidgets_ShouldSynchronizeWidgetIds_AndRejectDuplicates(
        string scenario)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var first = CreateUpdate(
            dashboard.FirstWidgetId,
            dashboard.DatasetId,
            "First updated",
            new WidgetLayoutRequest(0, 30, 12, 20)
        );

        var secondWidgetId = scenario switch
        {
            "Unknown" => Guid.NewGuid(),
            "Duplicate" => dashboard.FirstWidgetId,
            _ => dashboard.SecondWidgetId
        };

        DashboardWidgetUpdateRequest[] updates = scenario switch
        {
            "Missing" => [first],
            "Unknown" or "Duplicate" =>
            [
                first,
                CreateUpdate(
                    secondWidgetId,
                    dashboard.DatasetId,
                    "Second updated",
                    new WidgetLayoutRequest(12, 30, 12, 20)
                )
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(updates, 0),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        if (scenario == "Duplicate")
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertUnchangedAsync(dashboard.DashboardId, before);
            Assert.Equal(0L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
            return;
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadResponseRevisionAsync(response));
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        var saved = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.Equal(scenario == "Missing" ? 1 : 2, saved.Count);
        Assert.Equal("First updated", saved[dashboard.FirstWidgetId].Title);
        Assert.False(saved.ContainsKey(dashboard.SecondWidgetId));

        if (scenario == "Unknown")
        {
            Assert.Equal("Second updated", saved[secondWidgetId].Title);
        }
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnBadRequest_AndPreserveAllWidgets_WhenDatasetDoesNotExist()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "First changed",
                    new WidgetLayoutRequest(0, 30, 12, 20)
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    Guid.NewGuid(),
                    "Second changed",
                    new WidgetLayoutRequest(12, 30, 12, 20)
                )
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnNotFound_AndPreserveAllWidgets_WhenDashboardBelongsToAnotherUser()
    {
        var dashboardOwnerId = Guid.NewGuid();
        var anotherUserId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(dashboardOwnerId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            ValidUpdateRequest(dashboard),
            anotherUserId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnBadRequest_AndPreserveAllWidgets_WhenLayoutIsNull()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "First changed",
                    null
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.DatasetId,
                    "Second changed",
                    new WidgetLayoutRequest(12, 30, 12, 20)
                )
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnNotFound_WhenDashboardDoesNotExist()
    {
        var userId = Guid.NewGuid();

        using var request = CreatePutRequest(
            Guid.NewGuid(),
            new UpdateDashboardWidgetsRequest([], 0),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnBadRequest_AndPreserveAllWidgets_WhenWidgetCollectionIsNull()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(null, 0),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnBadRequest_AndPreserveAllWidgets_WhenUpdateIsNull()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(
                [
                    null,
                    CreateUpdate(
                        dashboard.SecondWidgetId,
                        dashboard.DatasetId,
                        "Second changed",
                        new WidgetLayoutRequest(12, 30, 12, 20)
                    )
                ],
                0
            ),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Theory]
    [InlineData(-1, 30, 12, 20)]
    [InlineData(0, -1, 12, 20)]
    [InlineData(0, 30, 5, 20)]
    [InlineData(0, 30, 12, 13)]
    [InlineData(13, 30, 12, 20)]
    public async Task UpdateDashboardWidgets_ShouldReturnBadRequest_AndPreserveAllWidgets_WhenGeometryIsInvalid(
        int x,
        int y,
        int width,
        int height)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(
                [
                    CreateUpdate(
                        dashboard.FirstWidgetId,
                        dashboard.DatasetId,
                        "First changed",
                        new WidgetLayoutRequest(x, y, width, height)
                    ),
                    CreateUpdate(
                        dashboard.SecondWidgetId,
                        dashboard.DatasetId,
                        "Second changed",
                        new WidgetLayoutRequest(12, 30, 12, 20)
                    )
                ],
                0
            ),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnConflict_AndPreserveAllWidgets_WhenCoordinatesApproachIntMaxValue()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(
                [
                    CreateUpdate(
                        dashboard.FirstWidgetId,
                        dashboard.DatasetId,
                        "First changed",
                        new WidgetLayoutRequest(0, int.MaxValue - 10, 12, 20)
                    ),
                    CreateUpdate(
                        dashboard.SecondWidgetId,
                        dashboard.DatasetId,
                        "Second changed",
                        new WidgetLayoutRequest(6, int.MaxValue - 5, 12, 20)
                    )
                ],
                0
            ),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldAcceptMoreThanOneHundredNonOverlappingWidgets()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);

        var widgets = Enumerable.Range(0, 128)
            .Select(index => CreateUpdate(
                Guid.NewGuid(),
                dashboard.DatasetId,
                $"Widget {index}",
                new WidgetLayoutRequest(0, index * WidgetLayout.MinHeight, 24, WidgetLayout.MinHeight)
            ))
            .ToArray();

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(widgets, 0),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        var saved = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.Equal(widgets.Length, saved.Count);
        Assert.All(widgets, widget => Assert.Contains(widget.WidgetId, saved.Keys));
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldAcceptVerticalEdgeContact_WhenBottomExceedsIntMaxValue()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(
                [
                    CreateUpdate(
                        dashboard.FirstWidgetId,
                        dashboard.DatasetId,
                        "First",
                        new WidgetLayoutRequest(0, int.MaxValue - 20, 12, 14)
                    ),
                    CreateUpdate(
                        dashboard.SecondWidgetId,
                        dashboard.DatasetId,
                        "Second",
                        new WidgetLayoutRequest(0, int.MaxValue - 6, 12, 14)
                    )
                ],
                0
            ),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldDetectCollisionWithEarlierTallWidget()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            new UpdateDashboardWidgetsRequest(
                [
                    CreateUpdate(
                        Guid.NewGuid(),
                        dashboard.DatasetId,
                        "Late overlap",
                        new WidgetLayoutRequest(0, 100, 12, 20)
                    ),
                    CreateUpdate(
                        Guid.NewGuid(),
                        dashboard.DatasetId,
                        "Earlier tall widget",
                        new WidgetLayoutRequest(0, 0, 12, 110)
                    ),
                    CreateUpdate(
                        Guid.NewGuid(),
                        dashboard.DatasetId,
                        "Adjacent widget",
                        new WidgetLayoutRequest(12, 0, 12, 20)
                    )
                ],
                0
            ),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnOk_WhenDashboardIsEmptyAndUpdateIsEmpty()
    {
        var userId = Guid.NewGuid();
        var resourceOwnerId = userId;
        var dashboard = new Dashboard(resourceOwnerId, "Empty dashboard");

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.AddRange(dashboard);
            await dbContext.SaveChangesAsync(CancellationToken);
        }

        using var request = CreatePutRequest(
            dashboard.Id,
            new UpdateDashboardWidgetsRequest([], 0),
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadResponseRevisionAsync(response));
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.Id));

        await using var verificationScope = _fixture.Services.CreateAsyncScope();
        var verificationContext = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var widgetCount = await verificationContext.Widgets.CountAsync(
            widget => widget.DashboardId == dashboard.Id,
            CancellationToken
        );

        Assert.Equal(0, widgetCount);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_UpdatesDateOnlyWhenCommittedStateChanges()
    {
        var owner = Guid.NewGuid();
        var seeded = await SeedDashboardAsync(owner);
        var previousDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dashboard = db.Dashboards.Where(item => item.Id == seeded.DashboardId);
        Task<DateTime?> ReadDateAsync() => dashboard
            .Select(item => item.LastUpdatedAtUtc)
            .SingleAsync(CancellationToken);

        var initial = ValidUpdateRequest(seeded).Widgets!.Select(widget => widget!).ToArray();
        var same = initial
            .Reverse()
            .Select(widget => widget with { Title = $" {widget.Title} " })
            .ToArray();
        var moved = initial
            .Select(widget => widget with { Layout = widget.Layout! with { Y = 40 } })
            .ToArray();
        var reconfigured = moved
            .Select(widget => widget with { Title = "New title" })
            .ToArray();
        var added = reconfigured.Append(
            CreateUpdate(Guid.NewGuid(), seeded.DatasetId, "New widget", new WidgetLayoutRequest(0, 70, 12, 20))
        ).ToArray();

        (DashboardWidgetUpdateRequest[] Widgets, long Expected, HttpStatusCode Status, bool ChangesDate)[] saves =
        [
            (initial, 0, HttpStatusCode.OK, true),
            (same, 1, HttpStatusCode.OK, false),
            (moved, 2, HttpStatusCode.OK, true),
            (reconfigured, 3, HttpStatusCode.OK, true),
            (added, 4, HttpStatusCode.OK, true),
            (reconfigured, 5, HttpStatusCode.OK, true),
            (added, 5, HttpStatusCode.Conflict, false)
        ];

        foreach (var (widgets, expected, status, changesDate) in saves)
        {
            await dashboard.ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.LastUpdatedAtUtc, previousDate),
                CancellationToken
            );
            using var request = CreatePutRequest(
                seeded.DashboardId, new UpdateDashboardWidgetsRequest(widgets, expected), owner);
            using var response = await _fixture.Client.SendAsync(request, CancellationToken);
            Assert.Equal(status, response.StatusCode);

            var date = await ReadDateAsync();
            if (changesDate)
            {
                Assert.True(date > previousDate);
            }
            else
            {
                Assert.Equal(previousDate, date);
            }

            Assert.Equal(status == HttpStatusCode.OK ? expected + 1 : 6,
                await ReadDashboardRevisionAsync(seeded.DashboardId));
        }
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldSynchronizeCreateUpdateDelete_WhenRequestIsValid()
    {
        var userId = Guid.NewGuid();
        var newWidgetId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);

        var updatedType = Enum.GetValues<WidgetType>()[^1];
        var updatedAggregation = Enum.GetValues<AggregationType>()[^1];

        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "ChangedTitle",
                    new WidgetLayoutRequest(2, 30, 12, 25),
                    type: updatedType,
                    groupByColumn: "Region",
                    measureColumn: "Revenue",
                    aggregation: updatedAggregation
                ),
                CreateUpdate(
                    newWidgetId,
                    dashboard.AlternateDatasetId,
                    "Orders by product 2",
                    new WidgetLayoutRequest(14, 30, 10, 24),
                    type: updatedType,
                    groupByColumn: "Product",
                    measureColumn: "Orders",
                    aggregation: updatedAggregation
                )
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );

        using var response = await _fixture.Client.SendAsync(
            request,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ReadResponseRevisionAsync(response));
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        var saved = await ReadSnapshotsAsync(dashboard.DashboardId);

        Assert.Equal(2, saved.Count);

        Assert.True(saved.ContainsKey(dashboard.FirstWidgetId));
        Assert.False(saved.ContainsKey(dashboard.SecondWidgetId));
        Assert.True(saved.ContainsKey(newWidgetId));

        var updatedWidget = saved[dashboard.FirstWidgetId];

        Assert.Equal("ChangedTitle", updatedWidget.Title);
        Assert.Equal(dashboard.DatasetId, updatedWidget.DatasetId);
        Assert.Equal(updatedType, updatedWidget.Type);
        Assert.Equal("Region", updatedWidget.GroupByColumn);
        Assert.Equal("Revenue", updatedWidget.MeasureColumn);
        Assert.Equal(updatedAggregation, updatedWidget.Aggregation);
        Assert.Equal(
            (2, 30, 12, 25),
            (updatedWidget.X, updatedWidget.Y, updatedWidget.Width, updatedWidget.Height)
        );

        Assert.Equal(
            before[dashboard.FirstWidgetId].CreatedAtUtc,
            updatedWidget.CreatedAtUtc
        );

        var createdWidget = saved[newWidgetId];

        Assert.Equal(newWidgetId, createdWidget.Id);
        Assert.Equal(dashboard.DashboardId, createdWidget.DashboardId);
        Assert.Equal(dashboard.AlternateDatasetId, createdWidget.DatasetId);
        Assert.Equal("Orders by product 2", createdWidget.Title);
        Assert.Equal(updatedType, createdWidget.Type);
        Assert.Equal("Product", createdWidget.GroupByColumn);
        Assert.Equal("Orders", createdWidget.MeasureColumn);
        Assert.Equal(updatedAggregation, createdWidget.Aggregation);
        Assert.Equal(
            (14, 30, 10, 24),
            (createdWidget.X, createdWidget.Y, createdWidget.Width, createdWidget.Height)
        );
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldReturnRevisionConflict_AndPreserveCommittedState_WhenRevisionIsStale()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);

        using (var firstRequest = CreatePutRequest(
            dashboard.DashboardId,
            ValidUpdateRequest(dashboard),
            userId))
        using (var firstResponse = await _fixture.Client.SendAsync(firstRequest, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
            Assert.Equal(1L, await ReadResponseRevisionAsync(firstResponse));
        }

        var committed = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        var newWidgetId = Guid.NewGuid();
        var staleRequestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "Stale update must not win",
                    new WidgetLayoutRequest(0, 40, 12, 20)
                ),
                CreateUpdate(
                    newWidgetId,
                    dashboard.DatasetId,
                    "Stale create must not happen",
                    new WidgetLayoutRequest(12, 40, 12, 20)
                )
            ],
            0
        );

        using var staleRequest = CreatePutRequest(
            dashboard.DashboardId,
            staleRequestBody,
            userId
        );
        using var staleResponse = await _fixture.Client.SendAsync(staleRequest, CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);

        var problem = await staleResponse.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal(0L, problem.GetProperty("expectedRevision").GetInt64());
        Assert.Equal(1L, problem.GetProperty("currentRevision").GetInt64());

        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        await AssertUnchangedAsync(dashboard.DashboardId, committed);
        Assert.False((await ReadSnapshotsAsync(dashboard.DashboardId)).ContainsKey(newWidgetId));
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldAllowTwoOwnedDashboardsToUseTheSameDataset()
    {
        var ownerId = Guid.NewGuid();
        var first = await SeedDashboardAsync(ownerId);
        var second = await SeedDashboardAsync(ownerId);

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var dataset = await context.Datasets.SingleAsync(
                item => item.Id == first.DatasetId,
                CancellationToken
            );
            var version = new DatasetVersion(dataset.Id, 1, ImportSourceFormat.Csv, "source.csv");
            version.MarkReady($"datasets/{dataset.Id:N}/result.parquet", 2, 2);
            context.DatasetVersions.Add(version);
            await context.SaveChangesAsync(CancellationToken);

            dataset.PublishVersion(version.Id);
            await context.SaveChangesAsync(CancellationToken);
        }

        foreach (var dashboard in new[] { first, second })
        {
            var widgetId = Guid.NewGuid();
            var body = new UpdateDashboardWidgetsRequest(
                [
                    CreateUpdate(
                        widgetId,
                        first.DatasetId,
                        "Shared source",
                        new WidgetLayoutRequest(0, 0, 12, 20)
                    )
                ],
                0
            );

            using var request = CreatePutRequest(dashboard.DashboardId, body, ownerId);
            using var response = await _fixture.Client.SendAsync(request, CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1L, await ReadResponseRevisionAsync(response));
            var widgets = await ReadSnapshotsAsync(dashboard.DashboardId);
            var saved = Assert.Single(widgets);
            Assert.Equal(widgetId, saved.Key);
            Assert.Equal(first.DatasetId, saved.Value.DatasetId);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("foreign")]
    public async Task UpdateDashboardWidgets_ShouldRejectWholeMixedRequest_WhenNewWidgetHasUnavailableDataset(
        string scenario)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);
        var unavailableDatasetId = scenario switch
        {
            "foreign" => (await SeedDashboardAsync(Guid.NewGuid())).DatasetId,
            "missing" => Guid.NewGuid(),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var newWidgetId = Guid.NewGuid();

        var requestBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "Should not update",
                    new WidgetLayoutRequest(0, 30, 12, 20)
                ),
                CreateUpdate(
                    newWidgetId,
                    unavailableDatasetId,
                    "Should not be created",
                    new WidgetLayoutRequest(12, 30, 12, 20)
                )
            ],
            0
        );

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Fact]
    public async Task UpdateDashboardWidgets_ShouldAcceptExactlyOneOfTwoCompetingRequests_WhenRevisionIsSame()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);

        var firstBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "Winner A first",
                    new WidgetLayoutRequest(0, 30, 12, 20)
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.DatasetId,
                    "Winner A second",
                    new WidgetLayoutRequest(12, 30, 12, 20)
                )
            ],
            0
        );

        var secondBody = new UpdateDashboardWidgetsRequest(
            [
                CreateUpdate(
                    dashboard.FirstWidgetId,
                    dashboard.DatasetId,
                    "Winner B first",
                    new WidgetLayoutRequest(0, 40, 12, 20)
                ),
                CreateUpdate(
                    dashboard.SecondWidgetId,
                    dashboard.DatasetId,
                    "Winner B second",
                    new WidgetLayoutRequest(12, 40, 12, 20)
                )
            ],
            0
        );

        using var firstRequest = CreatePutRequest(
            dashboard.DashboardId,
            firstBody,
            userId
        );
        using var secondRequest = CreatePutRequest(
            dashboard.DashboardId,
            secondBody,
            userId
        );

        var sendFirst = _fixture.Client.SendAsync(firstRequest, CancellationToken);
        var sendSecond = _fixture.Client.SendAsync(secondRequest, CancellationToken);
        var responses = await Task.WhenAll(sendFirst, sendSecond);

        using var firstResponse = responses[0];
        using var secondResponse = responses[1];

        var statuses = new[] { firstResponse.StatusCode, secondResponse.StatusCode };
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Conflict));
        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));

        var saved = await ReadSnapshotsAsync(dashboard.DashboardId);
        Assert.Equal(2, saved.Count);

        var firstWon = firstResponse.StatusCode == HttpStatusCode.OK;

        Assert.Equal(
            firstWon ? "Winner A first" : "Winner B first",
            saved[dashboard.FirstWidgetId].Title
        );
        Assert.Equal(
            firstWon ? "Winner A second" : "Winner B second",
            saved[dashboard.SecondWidgetId].Title
        );
        Assert.Equal(firstWon ? 30 : 40, saved[dashboard.FirstWidgetId].Y);
        Assert.Equal(firstWon ? 30 : 40, saved[dashboard.SecondWidgetId].Y);
    }

    [Fact]
    public async Task UnitOfWork_ShouldRollbackStagedCreateAndDelete_WhenRevisionChangesBeforeSave()
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);
        var newWidgetId = Guid.NewGuid();

        await using var winningScope = _fixture.Services.CreateAsyncScope();
        await using var losingScope = _fixture.Services.CreateAsyncScope();

        var winningDb = winningScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var losingDb = losingScope.ServiceProvider.GetRequiredService<AppDbContext>();

        var winningDashboard = await winningDb.Dashboards
            .SingleAsync(item => item.Id == dashboard.DashboardId, CancellationToken);
        var losingDashboard = await losingDb.Dashboards
            .SingleAsync(item => item.Id == dashboard.DashboardId, CancellationToken);
        var widgetToDelete = await losingDb.Widgets
            .SingleAsync(widget => widget.Id == dashboard.SecondWidgetId, CancellationToken);

        losingDb.Widgets.Remove(widgetToDelete);
        losingDb.Widgets.Add(new Widget(
            dashboard.DashboardId,
            dashboard.DatasetId,
            Enum.GetValues<WidgetType>()[0],
            "Must be rolled back",
            "Country",
            "Amount",
            Enum.GetValues<AggregationType>()[0],
            new WidgetLayout(12, 0, 12, 20),
            newWidgetId
        ));
        losingDashboard.AdvanceRevision();

        winningDashboard.AdvanceRevision();
        await winningDb.SaveChangesAsync(CancellationToken);

        var unitOfWork = (IUnitOfWork)losingDb;
        var exception = await Assert.ThrowsAsync<OptimisticConcurrencyException>(
            () => unitOfWork.SaveChangesAsync(CancellationToken));
        Assert.IsType<DbUpdateConcurrencyException>(exception.InnerException);

        Assert.Equal(1L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Null")]
    [InlineData("Negative")]
    public async Task UpdateDashboardWidgets_ShouldRejectMissingNullOrNegativeExpectedRevision(string scenario)
    {
        var userId = Guid.NewGuid();
        var dashboard = await SeedDashboardAsync(userId);
        var before = await ReadSnapshotsAsync(dashboard.DashboardId);
        var widgets = ValidUpdateRequest(dashboard).Widgets;

        object requestBody = scenario switch
        {
            "Missing" => new { widgets },
            "Null" => new { widgets, expectedRevision = (long?)null },
            "Negative" => new { widgets, expectedRevision = -1L },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        using var request = CreatePutRequest(
            dashboard.DashboardId,
            requestBody,
            userId
        );
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0L, await ReadDashboardRevisionAsync(dashboard.DashboardId));
        await AssertUnchangedAsync(dashboard.DashboardId, before);
    }
}
