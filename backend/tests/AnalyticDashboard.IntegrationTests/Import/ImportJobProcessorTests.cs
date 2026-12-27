using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportJobProcessorTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken =>
        TestContext.Current.CancellationToken;

    public ImportJobProcessorTests(
        ApiFixture fixture)
    {
        _fixture = fixture;
    }

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            Converters =
            {
                new JsonStringEnumConverter()
            }
        };

    private static HttpRequestMessage CreateGetRequest(
        Guid datasetId,
        Guid? userId = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/datasets/{datasetId}/import-status"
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

    private sealed class TestExecutor(bool supportsFormat) : IImportExecutor
    {
        public int CallCount { get; private set; }

        public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
        {
            return supportsFormat
                   && sourceFormat == ImportSourceFormat.Csv;
        }

        public Task<ImportArtifact> ImportAsync(
            string sourceStorageKey,
            string resultStorageDirectory,
            IImportPlan plan,
            CancellationToken cancellationToken)
        {
            CallCount++;

            throw new PermanentImportException(
                "Test import failure.",
                new InvalidOperationException()
            );
        }
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, null)]
    public async Task ProcessNextAsync_ShouldPublishDatasetVersionEvenIfQualityAssessmentTimesOut(
        bool assessmentTimesOut,
        int? expectedIssueCount)
    {
        var userId = Guid.NewGuid();

        var resourceOwnerId = userId;

        var dataset = new Dataset(
            resourceOwnerId,
            "Sales"
        );

        var version = new DatasetVersion(
            dataset.Id,
            1,
            ImportSourceFormat.Csv,
            "sales.csv"
        );

        var sourceStorageKey =
            $"tests/import-jobs/{Guid.NewGuid():N}/source.csv";

        string? resultStorageKey = null;

        var importJob = CsvTestData.CreateJob(
            ImportSourceFormat.Csv,
            version.Id,
            "sales.csv",
            sourceStorageKey,
            CsvTestData.Plan(3, new("Name", "VARCHAR"), new("Am\"ount", "BIGINT"), new("Country", "VARCHAR"))
        );

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            dbContext.Datasets.Add(dataset);
            dbContext.DatasetVersions.Add(version);
            dbContext.ImportJobs.Add(importJob);

            await dbContext.SaveChangesAsync(
                CancellationToken
            );
        }

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var fileStorage = scope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            var csv = """
                Name,"Am""ount",Country
                Alice,,Poland
                Bob,,
                Charlie,30,Poland
                """;

            await using var sourceStream =
                new MemoryStream(
                    Encoding.UTF8.GetBytes(csv)
                );

            await fileStorage.SaveAsync(
                sourceStorageKey,
                sourceStream,
                CancellationToken
            );
        }

        try
        {
            await using (var scope =
                _fixture.Services.CreateAsyncScope())
            {
                var services = scope.ServiceProvider;
                var processor = assessmentTimesOut
                    ? ActivatorUtilities.CreateInstance<ImportJobProcessor>(
                        services,
                        (object)new IImportExecutor[]
                        {
                            ActivatorUtilities.CreateInstance<DuckDbCsvImporter>(
                                services,
                                new ExpiredAssessmentTimeProvider()
                            )
                        }
                    )
                    : services.GetRequiredService<ImportJobProcessor>();

                var processed =
                    await processor.ProcessNextAsync(
                        CancellationToken
                    );

                Assert.True(
                    processed
                );
            }

            await using var verificationScope =
                _fixture.Services.CreateAsyncScope();

            var dbContext = verificationScope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            var storedDataset = await dbContext.Datasets
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == dataset.Id,
                    CancellationToken
                );

            var storedVersion = await dbContext.DatasetVersions
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == version.Id,
                    CancellationToken
                );

            var storedJob = await dbContext.ImportJobs
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == importJob.Id,
                    CancellationToken
                );

            Assert.Equal(
                version.Id,
                storedDataset.CurrentVersionId
            );

            Assert.Equal(
                DatasetVersionStatus.Ready,
                storedVersion.Status
            );

            resultStorageKey = Assert.IsType<string>(storedVersion.StorageKey);
            Assert.StartsWith(
                $"datasets/{dataset.Id:N}/versions/{version.Id:N}/attempts/",
                resultStorageKey
            );

            Assert.Equal(
                3,
                storedVersion.RowCount
            );

            Assert.Equal(
                3,
                storedVersion.ColumnCount
            );

            Assert.Equal(expectedIssueCount, storedVersion.QualityIssueCount);

            Assert.Equal(
                ImportJobStatus.Completed,
                storedJob.Status
            );

            Assert.NotNull(
                storedJob.StartedAtUtc
            );

            Assert.NotNull(
                storedJob.CompletedAtUtc
            );

            Assert.Null(
                storedJob.ErrorMessage
            );

            var fileStorage = verificationScope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            var resultExists = await fileStorage.ExistsAsync(
                resultStorageKey,
                CancellationToken
            );

            Assert.True(
                resultExists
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
                .ReadFromJsonAsync<ImportStatusResponse>(
                    JsonOptions,
                    CancellationToken
                );

            Assert.NotNull(result);

            Assert.Equal(
                importJob.Id,
                result.ImportJobId
            );

            Assert.Equal(
                version.Id,
                result.DatasetVersionId
            );

            Assert.Equal(
                ImportJobStatus.Completed,
                result.Status
            );

            Assert.NotNull(result.StartedAtUtc);

            Assert.NotNull(result.CompletedAtUtc);

            Assert.Null(result.ErrorMessage);

            using var rowsRequest = new HttpRequestMessage(HttpMethod.Get, $"/datasets/{dataset.Id}/rows");
            rowsRequest.Headers.Add(TestAuthHandler.UserIdHeader, userId.ToString());

            using var rowsResponse = await _fixture.Client.SendAsync(rowsRequest, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, rowsResponse.StatusCode);
            var rows = await rowsResponse.Content.ReadFromJsonAsync<DatasetRowsResponse>(CancellationToken);
            Assert.NotNull(rows);
            Assert.Equal(3, rows.TotalRows);
            Assert.Equal(2, rows.Items.Count(row => row["Am\"ount"] is null));
        }
        finally
        {
            await using var scope =
                _fixture.Services.CreateAsyncScope();

            var fileStorage = scope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            await fileStorage.DeleteAsync(
                sourceStorageKey,
                CancellationToken
            );

            if (resultStorageKey is not null)
            {
                await fileStorage.DeleteAsync(resultStorageKey, CancellationToken);
            }
        }
    }

    [Fact]
    public async Task ProcessNextAsync_ShouldFailJobAndVersion_WhenSourceFileDoesNotExist()
    {
        var userId = Guid.NewGuid();

        var resourceOwnerId = userId;

        var dataset = new Dataset(
            resourceOwnerId,
            "Broken dataset"
        );

        var version = new DatasetVersion(
            dataset.Id,
            1,
            ImportSourceFormat.Csv,
            "missing.csv"
        );

        var sourceStorageKey =
            $"tests/import-jobs/{Guid.NewGuid():N}/missing.csv";


        var importJob = CsvTestData.CreateJob(
            ImportSourceFormat.Csv,
            version.Id,
            "missing.csv",
            sourceStorageKey
        );

        await using (var scope =
            _fixture.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            dbContext.Datasets.Add(dataset);
            dbContext.DatasetVersions.Add(version);
            dbContext.ImportJobs.Add(importJob);

            await dbContext.SaveChangesAsync(
                CancellationToken
            );
        }

        try
        {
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

            await using var verificationScope =
                _fixture.Services.CreateAsyncScope();

            var dbContext = verificationScope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            var storedDataset = await dbContext.Datasets
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == dataset.Id,
                    CancellationToken
                );

            var storedVersion = await dbContext.DatasetVersions
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == version.Id,
                    CancellationToken
                );

            var storedJob = await dbContext.ImportJobs
                .AsNoTracking()
                .SingleAsync(
                    entity => entity.Id == importJob.Id,
                    CancellationToken
                );

            Assert.Null(
                storedDataset.CurrentVersionId
            );

            Assert.Equal(
                DatasetVersionStatus.Failed,
                storedVersion.Status
            );

            Assert.Null(
                storedVersion.StorageKey
            );

            Assert.Null(
                storedVersion.RowCount
            );

            Assert.Null(
                storedVersion.ColumnCount
            );

            Assert.Equal(
                ImportJobStatus.Failed,
                storedJob.Status
            );

            Assert.NotNull(
                storedJob.StartedAtUtc
            );

            Assert.NotNull(
                storedJob.CompletedAtUtc
            );

            Assert.False(
                string.IsNullOrWhiteSpace(
                    storedJob.ErrorMessage
                )
            );

        }
        finally
        {
            await using var scope =
                _fixture.Services.CreateAsyncScope();

            var fileStorage = scope.ServiceProvider
                .GetRequiredService<IFileStorage>();

            await fileStorage.DeleteAsync(
                sourceStorageKey,
                CancellationToken
            );

            await fileStorage.DeleteDirectoryAsync(
                $"datasets/{dataset.Id:N}",
                CancellationToken
            );
        }
    }

    [Theory]
    [InlineData("2.5", "INTEGER")]
    [InlineData("9007199254740993", "DOUBLE")]
    public async Task ProcessNextAsync_ShouldRejectLossyHistoricalPlanEvenWithMatchingDigest(string value, string type)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var dataset = new Dataset(Guid.NewGuid(), "Legacy import");
        var version = new DatasetVersion(dataset.Id, 1, ImportSourceFormat.Csv, "sales.csv");
        var key = $"datasets/{dataset.Id:N}/imports/{version.Id:N}/source.csv";
        var bytes = Encoding.UTF8.GetBytes($"Amount\n{value}\n");
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var plan = new DelimitedTextImportPlan(
            new DelimitedTextImportConfiguration(',', CsvFileEncoding.Utf8, true, '"', '"', false),
            [new("Amount", type)]
        ).WithValidation(1, new CsvRepairSummary(0, 0, 0, 0, 0, 0), digest);

        var job = CsvTestData.CreateJob(ImportSourceFormat.Csv, version.Id, "sales.csv", key, plan);
        await storage.SaveAsync(key, new MemoryStream(bytes), CancellationToken);
        try
        {
            db.AddRange(dataset, version, job);
            await db.SaveChangesAsync(CancellationToken);
            db.ChangeTracker.Clear();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>()
                .ProcessNextAsync(CancellationToken));

            var failed = await db.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, CancellationToken);
            Assert.Equal(ImportJobStatus.Failed, failed.Status);
            Assert.Contains("without loss", failed.ErrorMessage);
            Assert.Equal(1L, failed.AttemptNumber);
            var stored = await db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == version.Id, CancellationToken);
            Assert.Null(stored.StorageKey);
            Assert.Equal(DatasetVersionStatus.Failed, stored.Status);
            Assert.Null((await db.Datasets.AsNoTracking().SingleAsync(d => d.Id == dataset.Id, CancellationToken)).CurrentVersionId);
        }
        finally
        {
            await storage.DeleteAsync(key, CancellationToken);
        }
    }

    [Fact]
    public async Task ProcessNextAsync_ShouldFailHistoricalJobWithoutPlanBeforeAccessingSource()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dataset = new Dataset(Guid.NewGuid(), "Legacy import");
        var version = new DatasetVersion(dataset.Id, 1, ImportSourceFormat.Csv, "sales.csv");
        var job = CsvTestData.CreateJob(ImportSourceFormat.Csv, version.Id, "sales.csv", "missing.csv");
        db.AddRange(dataset, version, job);
        await db.SaveChangesAsync(CancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE import_jobs SET "Plan" = NULL WHERE "Id" = {job.Id}""", CancellationToken);
        db.ChangeTracker.Clear();

        var processor = scope.ServiceProvider.GetRequiredService<ImportJobProcessor>();
        Assert.True(await processor.ProcessNextAsync(CancellationToken));

        var failed = await db.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, CancellationToken);
        Assert.Equal(ImportJobStatus.Failed, failed.Status);
        Assert.Contains("validated import plan", failed.ErrorMessage);
        Assert.Equal(1L, failed.AttemptNumber);
        var stored = await db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == version.Id, CancellationToken);
        Assert.Equal(DatasetVersionStatus.Failed, stored.Status);
        Assert.Null(stored.StorageKey);
        Assert.Null((await db.Datasets.AsNoTracking().SingleAsync(d => d.Id == dataset.Id, CancellationToken)).CurrentVersionId);
        Assert.False(await processor.ProcessNextAsync(CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ProcessNextAsync_ShouldRequireExactlyOneMatchingExecutor(int matchingExecutorCount)
    {
        var dataset = new Dataset(Guid.NewGuid(), "Sales");

        var version = new DatasetVersion(
            dataset.Id,
            1,
            ImportSourceFormat.Csv,
            "sales.csv"
        );

        var job = CsvTestData.CreateJob(
            ImportSourceFormat.Csv,
            version.Id,
            "sales.csv",
            $"tests/import-jobs/{Guid.NewGuid():N}/source.csv"
        );

        await using var scope = _fixture.Services.CreateAsyncScope();

        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<AppDbContext>();

        context.AddRange(dataset, version, job);
        await context.SaveChangesAsync(CancellationToken);
        context.ChangeTracker.Clear();

        var nonMatchingExecutor = new TestExecutor(false);

        var matchingExecutors = Enumerable
            .Range(0, matchingExecutorCount)
            .Select(_ => new TestExecutor(true))
            .ToArray();

        IImportExecutor[] executors =
        [
            nonMatchingExecutor,
            ..matchingExecutors
        ];

        var processor = new ImportJobProcessor(
            services.GetRequiredService<IImportJobRepository>(),
            executors,
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<IOptions<ImportJobOptions>>(),
            TimeProvider.System,
            NullLogger<ImportJobProcessor>.Instance,
            services.GetRequiredService<IValidatedImportArtifactStore>()
        );

        try
        {
            Assert.True(
                await processor.ProcessNextAsync(CancellationToken)
            );

            Assert.Equal(0, nonMatchingExecutor.CallCount);

            Assert.All(matchingExecutors, executor =>
            {
                Assert.Equal(
                    matchingExecutorCount == 1 ? 1 : 0,
                    executor.CallCount
                );
            });

            context.ChangeTracker.Clear();

            var storedJob = await context.ImportJobs.SingleAsync(
                item => item.Id == job.Id,
                CancellationToken
            );

            var storedVersion = await context.DatasetVersions.SingleAsync(
                item => item.Id == version.Id,
                CancellationToken
            );

            if (matchingExecutorCount == 1)
            {
                Assert.Equal(ImportJobStatus.Failed, storedJob.Status);
                Assert.Equal("Test import failure.", storedJob.ErrorMessage);
                Assert.Equal(DatasetVersionStatus.Failed, storedVersion.Status);
            }
            else
            {
                Assert.Equal(ImportJobStatus.Running, storedJob.Status);
                Assert.Null(storedJob.ErrorMessage);
                Assert.Equal(DatasetVersionStatus.Pending, storedVersion.Status);
            }

            Assert.Equal(1L, storedJob.AttemptNumber);
        }
        finally
        {
            await context.Datasets
                .Where(item => item.Id == dataset.Id)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    private sealed class ExpiredAssessmentTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = base.CreateTimer(
                callback,
                state,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan
            );
            callback(state);

            return timer;
        }
    }
}
