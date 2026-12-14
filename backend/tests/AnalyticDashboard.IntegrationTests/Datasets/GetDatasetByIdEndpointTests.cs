using System.Net;
using System.Net.Http.Json;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Datasets;

public sealed class GetDatasetByIdEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetDatasetByIdEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateGetRequest(
        Guid datasetId,
        Guid? userId = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/datasets/{datasetId}"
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

    private async Task AddDatasetAsync(
        Dataset dataset,
        DatasetVersion? version = null)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        dbContext.Datasets.Add(dataset);

        await dbContext.SaveChangesAsync(
            CancellationToken
        );

        if (version is null)
        {
            return;
        }

        dbContext.DatasetVersions.Add(version);

        await dbContext.SaveChangesAsync(
            CancellationToken
        );

        dataset.PublishVersion(
            version.Id
        );

        await dbContext.SaveChangesAsync(
            CancellationToken
        );
    }

    [Fact]
    public async Task GetDatasetById_ShouldReturnOk_WhenDatasetBelongsToOwner()
    {
        var userId = Guid.NewGuid();

        var resourceOwnerId = userId;

        var dataset = new Dataset(
            resourceOwnerId,
            "Sales"
        );

        var storageKey = $"datasets/{dataset.Id}/sales.csv";

        var version = new DatasetVersion(
            dataset.Id,
            1,
            ImportSourceFormat.Csv,
            "sales.csv"
        );

        version.MarkReady(
            storageKey,
            25,
            4
        );

        await AddDatasetAsync(
            dataset,
            version
        );

        using var request = CreateGetRequest(
            dataset.Id,
            userId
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
            .ReadFromJsonAsync<DatasetResponse>(
                CancellationToken
            );

        Assert.NotNull(result);

        Assert.Equal(
            dataset.Id,
            result.Id
        );

        Assert.Equal(
            dataset.Name,
            result.Name
        );

        Assert.NotNull(
            result.CurrentVersion
        );

        Assert.Equal(
            version.Id,
            result.CurrentVersion.Id
        );

        Assert.Equal(
            version.VersionNumber,
            result.CurrentVersion.VersionNumber
        );

        Assert.Equal(
            version.OriginalFileName,
            result.CurrentVersion.OriginalFileName
        );

        Assert.Equal(
            25,
            result.CurrentVersion.RowCount
        );

        Assert.Equal(
            4,
            result.CurrentVersion.ColumnCount
        );
    }

    [Fact]
    public async Task GetDatasetById_ShouldReturnNotFound_WhenDatasetBelongsToDifferentUser()
    {
        var resourceOwnerId = TestAuthHandler.User2Id;

        var dataset = new Dataset(
            resourceOwnerId,
            "Private dataset"
        );

        await AddDatasetAsync(
            dataset
        );

        using var request = CreateGetRequest(
            dataset.Id,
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

    [Fact]
    public async Task DatasetReads_ShouldRejectCurrentVersionBelongingToAnotherUsersDataset()
    {
        var ownerId = Guid.NewGuid();
        var dataset = new Dataset(ownerId, "Owned dataset");
        var foreignDataset = new Dataset(Guid.NewGuid(), "Foreign dataset");
        var foreignVersion = new DatasetVersion(foreignDataset.Id, 1, ImportSourceFormat.Csv, "private.csv");
        foreignVersion.MarkReady($"datasets/{foreignDataset.Id:N}/result.parquet", 25, 4);

        await AddDatasetAsync(foreignDataset);
        await AddDatasetAsync(dataset, foreignVersion);

        using var detailRequest = CreateGetRequest(dataset.Id, ownerId);
        using var detailResponse = await _fixture.Client.SendAsync(detailRequest, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        var detail = await detailResponse.Content.ReadFromJsonAsync<DatasetResponse>(CancellationToken);
        Assert.NotNull(detail);
        Assert.Equal(dataset.Id, detail.Id);
        Assert.Null(detail.CurrentVersion);

        foreach (var endpoint in new[] { "profile", "rows" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/datasets/{dataset.Id}/{endpoint}");
            request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());

            using var response = await _fixture.Client.SendAsync(request, CancellationToken);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var queryRequest = new HttpRequestMessage(HttpMethod.Post, $"/datasets/{dataset.Id}/query");
        queryRequest.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        queryRequest.Content = JsonContent.Create(new QueryDatasetRequest(
            "Country",
            "Amount",
            "Sum"
        ));

        using var queryResponse = await _fixture.Client.SendAsync(queryRequest, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, queryResponse.StatusCode);
        var problem = await queryResponse.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(CancellationToken);
        Assert.NotNull(problem);
        Assert.Equal("Dataset has no ready version.", Assert.Single(problem.Errors["Query"]));
    }
}
