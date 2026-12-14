using System.Net;
using System.Net.Http.Json;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Datasets;

public sealed class DatasetManagementEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public DatasetManagementEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Rename_ShouldNormalizeNameAndAdvanceTimestampOnlyWhenNameChanges()
    {
        var ownerId = Guid.NewGuid();
        var dataset = new Dataset(ownerId, "Before");
        var name = string.Concat(Enumerable.Repeat("🚀", Dataset.MaxNameLength));
        var version = new DatasetVersion(dataset.Id, 1, ImportSourceFormat.Csv, "source.csv", sourceFileSizeBytes: 150);
        version.MarkReady("published.parquet", 10, 4, parquetFileSizeBytes: 800);

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.Datasets.AddRange(dataset, new Dataset(ownerId, name));
        context.DatasetVersions.Add(version);
        await context.SaveChangesAsync(CancellationToken);
        dataset.PublishVersion(version.Id);
        await context.SaveChangesAsync(CancellationToken);

        var earlier = DateTime.UnixEpoch;
        await context.Datasets.Where(item => item.Id == dataset.Id).ExecuteUpdateAsync(
            update => update.SetProperty(item => item.LastUpdatedAtUtc, earlier),
            CancellationToken
        );

        using var renamed = await SendAsync(HttpMethod.Patch, $"/datasets/{dataset.Id}", ownerId, $"   {name}   ");
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);

        using var details = await SendAsync(HttpMethod.Get, $"/datasets/{dataset.Id}", ownerId);
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        var saved = Assert.IsType<DatasetResponse>(
            await details.Content.ReadFromJsonAsync<DatasetResponse>(CancellationToken)
        );
        Assert.Equal(name, saved.Name);
        Assert.True(saved.LastUpdatedAtUtc > earlier);
        var current = Assert.IsType<DatasetVersionDetailsResponse>(saved.CurrentVersion);
        Assert.Equal(version.Id, current.Id);
        Assert.Equal(150, current.SourceFileSizeBytes);
        Assert.Equal(800, current.ParquetFileSizeBytes);

        using var repeated = await SendAsync(HttpMethod.Patch, $"/datasets/{dataset.Id}", ownerId, name);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);

        var persisted = await context.Datasets.AsNoTracking().SingleAsync(
            item => item.Id == dataset.Id,
            CancellationToken
        );
        Assert.Equal(saved.LastUpdatedAtUtc, persisted.LastUpdatedAtUtc);
        Assert.Equal(1, await context.DatasetVersions.CountAsync(item => item.DatasetId == dataset.Id, CancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("a", 201)]
    [InlineData("a\0b")]
    public async Task Rename_ShouldRejectInvalidNamesAndKeepDatasetUnchanged(string? name, int copies = 1)
    {
        var dataset = new Dataset(Guid.NewGuid(), "Original");
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.Datasets.Add(dataset);
        await context.SaveChangesAsync(CancellationToken);
        var before = await context.Datasets.AsNoTracking().SingleAsync(item => item.Id == dataset.Id, CancellationToken);

        var invalidName = name is null ? null : string.Concat(Enumerable.Repeat(name, copies));
        using var response = await SendAsync(HttpMethod.Patch, $"/datasets/{dataset.Id}", dataset.OwnerId, invalidName);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var saved = await context.Datasets.AsNoTracking().SingleAsync(item => item.Id == dataset.Id, CancellationToken);
        Assert.Equal(before.Name, saved.Name);
        Assert.Equal(before.LastUpdatedAtUtc, saved.LastUpdatedAtUtc);
    }

    [Fact]
    public async Task Usage_ShouldReturnOnlyDistinctOwnedDashboardsWithAttachedWidgets()
    {
        var ownerId = Guid.NewGuid();
        var dataset = new Dataset(ownerId, "Shared");
        var unused = new Dataset(ownerId, "Unused");
        var alpha = new Dashboard(ownerId, "Alpha");
        var beta = new Dashboard(ownerId, "Beta");
        var detachedOnly = new Dashboard(ownerId, "Detached only");
        var foreign = new Dashboard(Guid.NewGuid(), "Private");

        var detached = CreateWidget(detachedOnly, dataset);
        detached.DetachDataset();

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.Datasets.AddRange(dataset, unused);
        context.Dashboards.AddRange(beta, alpha, detachedOnly, foreign);
        context.Widgets.AddRange(
            CreateWidget(beta, dataset),
            CreateWidget(alpha, dataset),
            CreateWidget(alpha, dataset),
            CreateWidget(foreign, dataset),
            detached
        );
        await context.SaveChangesAsync(CancellationToken);

        using var response = await SendAsync(HttpMethod.Get, $"/datasets/{dataset.Id}/usage", ownerId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var usage = await response.Content.ReadFromJsonAsync<DatasetUsageDashboardResponse[]>(CancellationToken);
        Assert.Equal(
            new[] { new DatasetUsageDashboardResponse(alpha.Id, alpha.Name), new DatasetUsageDashboardResponse(beta.Id, beta.Name) },
            usage
        );

        using var empty = await SendAsync(HttpMethod.Get, $"/datasets/{unused.Id}/usage", ownerId);
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Empty(Assert.IsType<DatasetUsageDashboardResponse[]>(
            await empty.Content.ReadFromJsonAsync<DatasetUsageDashboardResponse[]>(CancellationToken)
        ));

        using var otherUsage = await SendAsync(HttpMethod.Get, $"/datasets/{dataset.Id}/usage", foreign.OwnerId);
        using var missingUsage = await SendAsync(HttpMethod.Get, $"/datasets/{Guid.NewGuid()}/usage", ownerId);
        using var otherRename = await SendAsync(HttpMethod.Patch, $"/datasets/{dataset.Id}", foreign.OwnerId, "New name");
        using var missingRename = await SendAsync(HttpMethod.Patch, $"/datasets/{Guid.NewGuid()}", ownerId, "New name");

        Assert.Equal(HttpStatusCode.NotFound, otherUsage.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingUsage.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherRename.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingRename.StatusCode);
        var saved = await context.Datasets.AsNoTracking().SingleAsync(item => item.Id == dataset.Id, CancellationToken);
        Assert.Equal("Shared", saved.Name);
        Assert.Equal(saved.CreatedAtUtc, saved.LastUpdatedAtUtc);
    }

    private static Widget CreateWidget(Dashboard dashboard, Dataset dataset) =>
        new(
            dashboard.Id,
            dataset.Id,
            WidgetType.BarChart,
            "Sales",
            "Country",
            "Amount",
            AggregationType.Sum,
            new WidgetLayout(0, 0, 6, 14)
        );

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        Guid ownerId,
        string? name = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());

        if (method == HttpMethod.Patch)
        {
            request.Content = JsonContent.Create(new RenameDatasetRequest(name));
        }

        return await _fixture.Client.SendAsync(request, CancellationToken);
    }
}
