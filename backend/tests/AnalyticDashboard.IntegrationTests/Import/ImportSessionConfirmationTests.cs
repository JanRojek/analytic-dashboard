using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Projects.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportSessionConfirmationTests : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public ImportSessionConfirmationTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Confirm_ShouldUseValidatedSchemaAndCreateOnlyOneJob()
    {
        var project = new Project(Guid.NewGuid(), "Confirmed CSV");
        var configuration = new CsvImportConfiguration(
            ';',
            CsvFileEncoding.Windows1250,
            true,
            '"',
            '"',
            false
        );

        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes(
            "Code;City;Amount\r\n001;Łódź;10\r\n002;Żary;20\r\n"
        );

        var session = await CreateSessionAsync(project, configuration, bytes);
        var url = SessionUrl(project, session);

        try
        {
            var settings = new CsvPreviewConfigurationRequest(
                ';',
                CsvFileEncoding.Windows1250,
                true,
                '"',
                '"',
                false
            );

            using var previewResponse = await PostAsync(
                project.OwnerId,
                url + "/preview",
                new ImportSessionPreviewRequest(session.Revision, settings)
            );
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);

            var preview = await previewResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(preview);

            var confirmation = new ConfirmImportSessionRequest(preview.Revision, "Custom name");

            using var premature = await PostAsync(project.OwnerId, url + "/confirm", confirmation);
            Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);

            using var invalid = await PostAsync(
                project.OwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(preview.Revision, ["BIGINT", "BIGINT", "BIGINT"])
            );
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

            using var validation = await PostAsync(
                project.OwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(preview.Revision, ["VARCHAR", "VARCHAR", "BIGINT"])
            );
            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(validated);
            Assert.Equal(2, validated.Plan.ValidatedRowCount);

            using var stale = await PostAsync(project.OwnerId, url + "/confirm", confirmation);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var reconfiguredResponse = await PostAsync(
                project.OwnerId,
                url + "/preview",
                new ImportSessionPreviewRequest(validated.Revision, settings)
            );
            Assert.Equal(HttpStatusCode.OK, reconfiguredResponse.StatusCode);

            var reconfigured = await reconfiguredResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(reconfigured);

            using var unvalidated = await PostAsync(
                project.OwnerId,
                url + "/confirm",
                confirmation with { ExpectedRevision = reconfigured.Revision }
            );
            Assert.Equal(HttpStatusCode.Conflict, unvalidated.StatusCode);

            using var revalidation = await PostAsync(
                project.OwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    reconfigured.Revision,
                    ["VARCHAR", "VARCHAR", "BIGINT"]
                )
            );
            Assert.Equal(HttpStatusCode.OK, revalidation.StatusCode);

            var revalidated = await revalidation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(revalidated);

            confirmation = confirmation with { ExpectedRevision = revalidated.Revision };

            using var foreign = await PostAsync(Guid.NewGuid(), url + "/confirm", confirmation);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            var requests = await Task.WhenAll(
                PostAsync(project.OwnerId, url + "/confirm", confirmation),
                PostAsync(project.OwnerId, url + "/confirm", confirmation)
            );

            ImportCsvDatasetResponse result;

            using (var first = requests[0])
            using (var second = requests[1])
            {
                Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
                Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);

                result = (await first.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(
                    JsonOptions,
                    CancellationToken
                ))!;

                var repeated = await second.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(
                    JsonOptions,
                    CancellationToken
                );

                Assert.NotNull(result);
                Assert.Equal(result, repeated);
                Assert.Equal(session.DatasetId, result.DatasetId);
                Assert.Equal(session.DatasetVersionId, result.DatasetVersionId);
            }

            await using (var processingScope = _fixture.Services.CreateAsyncScope())
            {
                var processor = processingScope.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            await using var verification = _fixture.Services.CreateAsyncScope();
            var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = verification.ServiceProvider.GetRequiredService<LocalFileStorage>();

            var job = await context.ImportJobs.SingleAsync(
                item => item.DatasetVersionId == result.DatasetVersionId,
                CancellationToken
            );
            Assert.Equal(result.ImportJobId, job.Id);
            Assert.Equal(ImportJobStatus.Completed, job.Status);
            Assert.Equal("VARCHAR", job.Plan!.Columns[0].Type);

            var dataset = await context.Datasets.SingleAsync(
                item => item.Id == result.DatasetId,
                CancellationToken
            );
            Assert.Equal("Custom name", dataset.Name);
            Assert.Equal(result.DatasetVersionId, dataset.CurrentVersionId);

            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );
            Assert.Equal("source.csv", version.OriginalFileName);
            Assert.Equal(2, version.RowCount);
            Assert.Equal(3, version.ColumnCount);
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);

            Assert.True(await storage.ExistsAsync(session.SourceStorageKey, CancellationToken));

            await storage.ExecuteWithReadLeaseAsync(
                version.StorageKey!,
                async (path, ct) =>
                {
                    await using var connection = new DuckDBConnection("DataSource=:memory:");
                    await connection.OpenAsync(ct);

                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT Code, City, Amount FROM read_parquet($path) ORDER BY Code";
                    command.Parameters.Add(new DuckDBParameter("path", path));

                    await using var reader = await command.ExecuteReaderAsync(ct);
                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal("001", reader.GetString(0));
                    Assert.Equal("Łódź", reader.GetString(1));
                    Assert.Equal(10L, reader.GetInt64(2));

                    return true;
                },
                CancellationToken
            );
        }
        finally
        {
            await DeleteProjectAsync(project);
        }
    }

    [Fact]
    public async Task Validate_ShouldRejectUnclosedQuoteAndPreventConfirmation()
    {
        var project = new Project(Guid.NewGuid(), "Invalid CSV");
        var configuration = new CsvImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        var bytes = Encoding.UTF8.GetBytes(
            "Code;City;Amount\n001;Paris;10\n002;\"unclosed;20\n003;Berlin;30\n"
        );

        var session = await CreateSessionAsync(project, configuration, bytes);
        var url = SessionUrl(project, session);

        try
        {
            using var validation = await PostAsync(
                project.OwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null)
            );
            Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);

            using var problem = JsonDocument.Parse(
                await validation.Content.ReadAsStringAsync(CancellationToken)
            );

            var diagnostics = problem.RootElement.GetProperty("diagnostics");

            Assert.False(diagnostics.GetProperty("isComplete").GetBoolean());
            Assert.True(diagnostics.GetProperty("hasUncertainRecordBoundaries").GetBoolean());
            Assert.Equal(2L, diagnostics.GetProperty("completedRecordCount").GetInt64());
            Assert.Equal(0L, diagnostics.GetProperty("affectedCompletedRecordCount").GetInt64());

            var issue = diagnostics.GetProperty("issues")[0];

            Assert.Equal("UnclosedQuote", issue.GetProperty("kind").GetString());
            Assert.Equal(3L, issue.GetProperty("recordNumber").GetInt64());

            using var confirmation = await PostAsync(
                project.OwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(session.Revision, "Invalid dataset")
            );
            Assert.Equal(HttpStatusCode.Conflict, confirmation.StatusCode);

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var stored = await context.ImportSessions.SingleAsync(
                item => item.Id == session.Id,
                CancellationToken
            );
            Assert.Null(stored.Plan!.ValidatedRowCount);
            Assert.Equal(session.Revision, stored.Revision);
            Assert.False(await context.Datasets.AnyAsync(
                item => item.Id == session.DatasetId,
                CancellationToken
            ));
        }
        finally
        {
            await DeleteProjectAsync(project);
        }
    }

    [Fact]
    public async Task Validate_ShouldReportAllKnownWidthIssuesWithBoundedDetails()
    {
        var project = new Project(Guid.NewGuid(), "CSV structural diagnostics");

        var configuration = new CsvImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        var csv = new StringBuilder(
            "Code;City;Amount\r\n001;\"New\r\nYork\";10\r\n002;Paris;20;extra\r\n\r\n"
        );

        for (var index = 0; index < 105; index++)
        {
            csv.Append("003;Berlin\r\n");
        }

        var session = await CreateSessionAsync(
            project,
            configuration,
            Encoding.UTF8.GetBytes(csv.ToString())
        );

        var url = SessionUrl(project, session);

        try
        {
            using var validation = await PostAsync(
                project.OwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null)
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);

            using var problem = JsonDocument.Parse(
                await validation.Content.ReadAsStringAsync(CancellationToken)
            );

            var root = problem.RootElement;
            var diagnostics = root.GetProperty("diagnostics");
            var issues = diagnostics.GetProperty("issues");

            Assert.Equal("csv_structural_issues", root.GetProperty("code").GetString());
            Assert.Equal(session.Revision, root.GetProperty("revision").GetInt64());

            Assert.True(diagnostics.GetProperty("isComplete").GetBoolean());
            Assert.False(diagnostics.GetProperty("hasUncertainRecordBoundaries").GetBoolean());

            Assert.Equal(109L, diagnostics.GetProperty("completedRecordCount").GetInt64());
            Assert.Equal(107L, diagnostics.GetProperty("affectedCompletedRecordCount").GetInt64());
            Assert.Equal(105L, diagnostics.GetProperty("missingFieldRecordCount").GetInt64());
            Assert.Equal(1L, diagnostics.GetProperty("extraFieldRecordCount").GetInt64());
            Assert.Equal(1L, diagnostics.GetProperty("blankRecordCount").GetInt64());

            Assert.True(diagnostics.GetProperty("issuesTruncated").GetBoolean());
            Assert.Equal(100, issues.GetArrayLength());

            var extra = issues[0];

            Assert.Equal("ExtraFields", extra.GetProperty("kind").GetString());
            Assert.Equal(3L, extra.GetProperty("recordNumber").GetInt64());
            Assert.Equal(4L, extra.GetProperty("actualFieldCount").GetInt64());

            var missing = issues[2];

            Assert.Equal("MissingFields", missing.GetProperty("kind").GetString());
            Assert.Equal(5L, missing.GetProperty("recordNumber").GetInt64());
            Assert.Equal(2L, missing.GetProperty("actualFieldCount").GetInt64());

            using var confirmation = await PostAsync(
                project.OwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(session.Revision, "Invalid dataset")
            );

            Assert.Equal(HttpStatusCode.Conflict, confirmation.StatusCode);
        }
        finally
        {
            await DeleteProjectAsync(project);
        }
    }

    // Seed a preview so malformed source files can exercise the independent
    // validation guard without relying on what DuckDB can sniff from a sample.
    private async Task<ImportSession> CreateSessionAsync(
        Project project,
        CsvImportConfiguration configuration,
        byte[] sourceBytes)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var now = DateTime.UtcNow;

        var session = new ImportSession(
            project.Id,
            "source.csv",
            sourceBytes.LongLength,
            now,
            TimeSpan.FromHours(24)
        );

        session.MarkReady(now);
        session.SetPreview(new CsvImportPlan(configuration, new CsvImportColumn[]
        {
            new("Code", "BIGINT"),
            new("City", "VARCHAR"),
            new("Amount", "BIGINT")
        }), now);

        context.Projects.Add(project);
        context.ImportSessions.Add(session);
        await context.SaveChangesAsync(CancellationToken);

        await using var source = new MemoryStream(sourceBytes);
        await storage.SaveAsync(session.SourceStorageKey, source, CancellationToken);

        return session;
    }

    private async Task<HttpResponseMessage> PostAsync<T>(
        Guid ownerId,
        string url,
        T body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        request.Headers.Add("X-Aperture-Request", "fetch");
        request.Content = JsonContent.Create(body, options: JsonOptions);

        return await _fixture.Client.SendAsync(request, CancellationToken);
    }

    private static string SessionUrl(Project project, ImportSession session)
    {
        return $"/projects/{project.Id}/datasets/import-sessions/{session.Id}";
    }

    private async Task DeleteProjectAsync(Project project)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var deletionStore = scope.ServiceProvider.GetRequiredService<IProjectDeletionStore>();
        await deletionStore.DeleteAsync(project.Id, project.OwnerId, CancellationToken);

        var processor = scope.ServiceProvider.GetRequiredService<StorageCleanupProcessor>();

        for (var index = 0; index < 20; index++)
        {
            if (!await processor.ProcessNextAsync(CancellationToken))
            {
                break;
            }
        }
    }
}
