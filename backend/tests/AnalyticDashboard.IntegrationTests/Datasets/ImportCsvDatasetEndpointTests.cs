using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Datasets;

public sealed class ImportCsvDatasetEndpointTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public ImportCsvDatasetEndpointTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static HttpRequestMessage CreateImportRequest(
        string fileName,
        string content,
        Guid? userId = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/datasets/import/csv"
        );

        request.Headers.Add("X-Aperture-Request", "fetch");

        if (userId.HasValue)
        {
            request.Headers.Add(
                TestAuthHandler.UserIdHeader,
                userId.Value.ToString()
            );
        }

        var multipart = new MultipartFormDataContent();

        var fileContent = new ByteArrayContent(
            Encoding.UTF8.GetBytes(content)
        );

        fileContent.Headers.ContentType =
            new MediaTypeHeaderValue("text/csv");

        multipart.Add(
            fileContent,
            "file",
            fileName
        );

        request.Content = multipart;

        return request;
    }

    [Theory]
    [InlineData("sales", 1, 0)]
    [InlineData("a", 200, 0)]
    [InlineData("🚀", 200, 0)]
    [InlineData("a", 200, 51)]
    [InlineData("🚀", 200, 51)]
    public async Task ImportCsvDataset_ShouldCreatePendingImportForOwner(
        string text,
        int repeatCount,
        int padding)
    {
        var userId = Guid.NewGuid();
        var datasetName = string.Concat(Enumerable.Repeat(text, repeatCount));
        var fileName = datasetName + new string(' ', padding) + ".csv";

        var resourceOwnerId = userId;


        string? sourceStorageKey = null;

        try
        {
            const string csv = "Name,Amount\nŁódź,10\nB,20\n";
            using var request = CreateImportRequest(fileName, csv, userId);

            using var response = await _fixture.Client.SendAsync(
                request,
                CancellationToken
            );

            Assert.Equal(
                HttpStatusCode.Accepted,
                response.StatusCode
            );

            var result = await response.Content
                .ReadFromJsonAsync<ImportCsvDatasetResponse>(
                    CancellationToken
                );

            Assert.NotNull(result);

            await using var scope =
                _fixture.Services.CreateAsyncScope();

            var dbContext = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            var dataset = await dbContext.Datasets
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == result.DatasetId,
                    CancellationToken
                );

            var version = await dbContext.DatasetVersions
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == result.DatasetVersionId,
                    CancellationToken
                );

            var importJob = await dbContext.ImportJobs
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == result.ImportJobId,
                    CancellationToken
                );

            Assert.Equal(
                userId,
                dataset.OwnerId
            );

            Assert.Equal(
                datasetName,
                dataset.Name
            );

            Assert.Null(
                dataset.CurrentVersionId
            );
            Assert.Equal(dataset.CreatedAtUtc, dataset.LastUpdatedAtUtc);
            Assert.Equal((long)Encoding.UTF8.GetByteCount(csv), version.SourceFileSizeBytes);
            Assert.Null(version.ParquetFileSizeBytes);

            Assert.Equal(
                dataset.Id,
                version.DatasetId
            );

            Assert.Equal(
                1,
                version.VersionNumber
            );

            Assert.Equal(
                fileName,
                version.OriginalFileName
            );

            Assert.Equal(
                DatasetVersionStatus.Pending,
                version.Status
            );

            Assert.Null(
                version.StorageKey
            );

            Assert.Null(
                version.RowCount
            );

            Assert.Null(
                version.ColumnCount
            );

            Assert.Equal(
                version.Id,
                importJob.DatasetVersionId
            );

            Assert.Equal(
                fileName,
                importJob.SourceFileName
            );

            Assert.Equal(
                ImportJobStatus.Pending,
                importJob.Status
            );

            Assert.Null(
                importJob.ErrorMessage
            );

            Assert.Null(
                importJob.StartedAtUtc
            );

            Assert.Null(
                importJob.CompletedAtUtc
            );

            sourceStorageKey = importJob.SourceStorageKey;

            var fileStorage = scope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            var sourceExists = await fileStorage.ExistsAsync(
                sourceStorageKey,
                CancellationToken
            );

            Assert.True(
                sourceExists
            );
        }
        finally
        {
            if (sourceStorageKey is not null)
            {
                await using var scope =
                    _fixture.Services.CreateAsyncScope();

                var fileStorage = scope.ServiceProvider
                    .GetRequiredService<IFileStorage>();

                await fileStorage.DeleteAsync(
                    sourceStorageKey,
                    CancellationToken
                );
            }
        }
    }

}
