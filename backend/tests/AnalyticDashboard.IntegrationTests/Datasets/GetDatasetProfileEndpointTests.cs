using System.Net;
using System.Net.Http.Json;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AnalyticDashboard.IntegrationTests.Import;

namespace AnalyticDashboard.IntegrationTests.Datasets;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class GetDatasetProfileEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public GetDatasetProfileEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetDatasetProfile_ShouldReturnProfileForImportedDataset()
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
                Name,Amount,Country
                Alice,10,Poland
                Bob,20,Germany
                Charlie,30,Poland
                """,
                ["VARCHAR", "BIGINT", "VARCHAR"],
                CancellationToken
            );

            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<AppDbContext>();

                var importJob = await dbContext.ImportJobs
                    .AsNoTracking()
                    .SingleAsync(
                        job =>
                            job.Id == importResult.ImportJobId,
                        CancellationToken
                    );

                sourceStorageKey =
                    importJob.SourceStorageKey;
            }

            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var processor = scope.ServiceProvider
                    .GetRequiredService<ImportJobProcessor>();

                var processed =
                    await processor.ProcessNextAsync(
                        CancellationToken
                    );

                Assert.True(
                    processed
                );
            }

            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<AppDbContext>();

                var version = await dbContext.DatasetVersions
                    .AsNoTracking()
                    .SingleAsync(
                        entity =>
                            entity.Id
                            == importResult.DatasetVersionId,
                        CancellationToken
                    );

                Assert.Equal(
                    DatasetVersionStatus.Ready,
                    version.Status
                );

                resultStorageKey =
                    version.StorageKey;

                Assert.NotNull(
                    resultStorageKey
                );
            }

            using var profileRequest =
                CreateProfileRequest(
                    importResult.DatasetId,
                    userId
                );

            using var profileResponse =
                await _fixture.Client.SendAsync(
                    profileRequest,
                    CancellationToken
                );

            Assert.Equal(
                HttpStatusCode.OK,
                profileResponse.StatusCode
            );

            var profile = await profileResponse.Content
                .ReadFromJsonAsync<DatasetProfileResponse>(
                    CancellationToken
                );

            Assert.NotNull(
                profile
            );

            Assert.Equal(
                importResult.DatasetId,
                profile.Id
            );

            Assert.Equal(
                "sales",
                profile.Name
            );

            Assert.Equal(
                "sales.csv",
                profile.OriginalFileName
            );

            Assert.Equal(
                3,
                profile.RowCount
            );

            Assert.Equal(
                3,
                profile.ColumnCount
            );

            Assert.Equal(
                3,
                profile.Columns.Count
            );

            var amountColumn = profile.Columns.Single(
                column =>
                    column.Name == "Amount"
            );

            Assert.Equal(
                "number",
                amountColumn.Type
            );

            Assert.Equal(
                0,
                amountColumn.NullCount
            );

            Assert.Equal(
                "10",
                amountColumn.Min
            );

            Assert.Equal(
                "30",
                amountColumn.Max
            );

            Assert.NotNull(
                amountColumn.Avg
            );

            Assert.Equal(
                20d,
                amountColumn.Avg.Value
            );

            Assert.Equal(
                3,
                profile.PreviewRows.Count
            );

            var foreignOwnerId = Guid.NewGuid();

            using var foreignProfile = CreateProfileRequest(
                importResult.DatasetId,
                foreignOwnerId
            );
            using var foreignProfileResponse = await _fixture.Client.SendAsync(
                foreignProfile,
                CancellationToken
            );
            Assert.Equal(HttpStatusCode.NotFound, foreignProfileResponse.StatusCode);

            var datasetUrl = $"/datasets/{importResult.DatasetId}";
            using var foreignRows = new HttpRequestMessage(HttpMethod.Get, $"{datasetUrl}/rows");
            foreignRows.Headers.Add(TestAuthHandler.UserIdHeader, foreignOwnerId.ToString());

            using var foreignRowsResponse = await _fixture.Client.SendAsync(
                foreignRows,
                CancellationToken
            );
            Assert.Equal(HttpStatusCode.NotFound, foreignRowsResponse.StatusCode);

            using var foreignQuery = new HttpRequestMessage(HttpMethod.Post, $"{datasetUrl}/query");
            foreignQuery.Content = JsonContent.Create(new QueryDatasetRequest("Country", "Amount", "Sum"));
            foreignQuery.Headers.Add(TestAuthHandler.UserIdHeader, foreignOwnerId.ToString());
            foreignQuery.Headers.Add("X-Aperture-Request", "fetch");

            using var foreignQueryResponse = await _fixture.Client.SendAsync(
                foreignQuery,
                CancellationToken
            );
            Assert.Equal(HttpStatusCode.NotFound, foreignQueryResponse.StatusCode);
        }
        finally
        {
            await using var scope =
                _fixture.Services.CreateAsyncScope();

            var fileStorage = scope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            if (sourceStorageKey is not null)
            {
                await fileStorage.DeleteAsync(
                    sourceStorageKey,
                    CancellationToken
                );
            }

            if (resultStorageKey is not null)
            {
                await fileStorage.DeleteAsync(
                    resultStorageKey,
                    CancellationToken
                );
            }
        }
    }

    private static HttpRequestMessage CreateProfileRequest(
        Guid datasetId,
        Guid userId)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/datasets/{datasetId}/profile"
        );

        request.Headers.Add(
            TestAuthHandler.UserIdHeader,
            userId.ToString()
        );

        return request;
    }

}
