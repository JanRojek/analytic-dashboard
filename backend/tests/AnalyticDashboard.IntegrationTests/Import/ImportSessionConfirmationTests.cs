using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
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

    [Theory]
    [InlineData("data.tsv", '\t', true, false)]
    [InlineData("data.TSV", ';', false, false)]
    [InlineData("repair.tsv", '\t', false, true)]
    [InlineData("single.tsv", null, true, false)]
    public async Task TsvImport_ShouldPreserveFormatAndPublishValidatedValues(
        string fileName, char? delimiter, bool inferDialect, bool repair)
    {
        var ownerId = Guid.NewGuid();
        const string quotedValue = "north\tend\r\nsouth";
        var text = delimiter is { } separator
            ? $"Code{separator}Note\r\n001{separator}\"{quotedValue}\"\n"
                + (repair ? "002\r" : $"002{separator}plain\r")
            : $"Note\r\n\"{quotedValue}\"\nplain\r";
        var bytes = Encoding.UTF8.GetBytes(text);

        using var upload = new HttpRequestMessage(HttpMethod.Post, "/datasets/import-sessions/tsv");
        upload.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        upload.Headers.Add("X-Aperture-Request", "fetch");
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", fileName);
        upload.Content = form;
        using var uploaded = await _fixture.Client.SendAsync(upload, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var uploadResponse = await uploaded.Content.ReadFromJsonAsync<ImportSessionResponse>(JsonOptions, CancellationToken);
        Assert.NotNull(uploadResponse);

        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var session = await context.ImportSessions.AsNoTracking().SingleAsync(
            item => item.Id == uploadResponse.Id, CancellationToken);
        var url = SessionUrl(session);

        try
        {
            Assert.Equal(url, uploaded.Headers.Location?.OriginalString);
            Assert.Equal("TSV", uploadResponse.SourceFormat);
            Assert.Equal(fileName, uploadResponse.OriginalFileName);
            Assert.Equal(bytes.Length, uploadResponse.FileSizeBytes);
            Assert.Equal(ImportSourceFormat.Tsv, session.SourceFormat);
            Assert.EndsWith("/source.tsv", session.SourceStorageKey);

            var raw = await GetJsonAsync<ImportSessionRawPreviewResponse>(ownerId, url + "/raw-preview");
            Assert.Equal(text, raw.Text);
            Assert.Equal(CsvFileEncoding.Utf8, raw.Encoding);
            Assert.False(raw.IsTruncated);

            var settings = inferDialect ? null : new CsvPreviewConfigurationRequest(
                delimiter, CsvFileEncoding.Utf8, true, '"', '"', true);
            using var previewResponse = await PostAsync(ownerId, url + "/preview", new ImportSessionPreviewRequest(
                uploadResponse.Revision, settings, repair ? ["Code", "Note"] : null));
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            var preview = await previewResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(delimiter, preview.Configuration.Delimiter);
            Assert.True(preview.Configuration.HasHeader);

            string[] columns = delimiter is null ? ["Note"] : ["Code", "Note"];
            string[] firstRow = delimiter is null ? [quotedValue] : ["001", quotedValue];
            string?[] secondRow = delimiter is null ? ["plain"] : ["002", repair ? null : "plain"];
            Assert.Equal(columns, preview.Columns.Select(column => column.Name));
            if (!repair)
            {
                Assert.False(preview.IsSchemaOnly);
                Assert.Equal(2, preview.Rows.Count);
                Assert.Equal(firstRow, preview.Rows[0]);
                Assert.Equal(secondRow, preview.Rows[1]);
            }

            var validationRequest = new ImportSessionValidationRequest(
                preview.Revision, columns.Select(_ => "VARCHAR").ToArray());
            if (repair)
            {
                using var strict = await PostAsync(ownerId, url + "/validate", validationRequest);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, strict.StatusCode);
                var problem = await strict.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
                Assert.Equal("csv_structural_issues", problem.GetProperty("code").GetString());
                Assert.Equal("Import structure validation failed", problem.GetProperty("title").GetString());
                validationRequest = validationRequest with
                {
                    RepairOptions = new CsvRepairOptions(PadMissingTrailingFields: true)
                };
            }

            using var validation = await PostAsync(ownerId, url + "/validate", validationRequest);
            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);
            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            Assert.Equal(2, validated.Plan.ValidatedRowCount);
            if (repair)
            {
                Assert.Equal(1, validated.Plan.RepairSummary?.PaddedRecordCount);
            }

            using var confirmation = await PostAsync(
                ownerId, url + "/confirm", new ConfirmImportSessionRequest(validated.Revision, "Imported TSV"));
            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);
            var result = await confirmation.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(result);
            Assert.Equal(session.DatasetId, result.DatasetId);
            Assert.Equal(session.DatasetVersionId, result.DatasetVersionId);

            await using (var processingScope = _fixture.Services.CreateAsyncScope())
            {
                var processor = processingScope.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            var job = await context.ImportJobs.AsNoTracking().SingleAsync(item => item.Id == result.ImportJobId, CancellationToken);
            var version = await context.DatasetVersions.AsNoTracking().SingleAsync(
                item => item.Id == result.DatasetVersionId, CancellationToken);
            Assert.Equal(ImportJobStatus.Completed, job.Status);
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(ImportSourceFormat.Tsv, job.SourceFormat);
            Assert.Equal(ImportSourceFormat.Tsv, version.SourceFormat);
            Assert.Equal(fileName, version.OriginalFileName);
            Assert.Equal(session.SourceStorageKey, job.SourceStorageKey);
            Assert.Equal(2, version.RowCount);
            Assert.Equal(columns.Length, version.ColumnCount);
            var storedPlan = Assert.IsType<DelimitedTextImportPlan>(job.Plan);
            Assert.Equal(delimiter, storedPlan.Configuration.Delimiter);
            Assert.NotNull(storedPlan.ValidatedContentSha256);
            Assert.True(storedPlan.PreservesLeadingFeff);
            Assert.Equal(validated.Plan.ValidatedContentSha256, storedPlan.ValidatedContentSha256);
            Assert.Equal(validated.Plan.RepairSummary, storedPlan.RepairSummary);

            var confirmed = await GetJsonAsync<ImportSessionResponse>(ownerId, url);
            Assert.Equal("TSV", confirmed.SourceFormat);
            Assert.Equal(ImportSessionStatus.Confirmed, confirmed.Status);
            Assert.Equal(job.Id, confirmed.ConfirmedImportJobId);
            var list = await GetJsonAsync<GetDatasetsResponse>(ownerId, "/datasets");
            var item = Assert.Single(list.Items);
            Assert.Equal(result.DatasetId, item.Id);
            Assert.Equal(result.DatasetVersionId, item.CurrentVersion?.Id);
            Assert.Equal("TSV", item.SourceFormat);

            var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();
            await storage.ExecuteWithReadLeaseAsync(
                version.StorageKey!,
                async (path, ct) =>
                {
                    await using var connection = new DuckDBConnection("DataSource=:memory:");
                    await connection.OpenAsync(ct);
                    await using var command = connection.CreateCommand();
                    command.CommandText = delimiter is null
                        ? "SELECT Note FROM read_parquet($path) ORDER BY Note"
                        : "SELECT Code, Note FROM read_parquet($path) ORDER BY Code";
                    command.Parameters.Add(new DuckDBParameter("path", path));
                    await using var reader = await command.ExecuteReaderAsync(ct);

                    foreach (var expectedRow in new[] { firstRow, secondRow })
                    {
                        Assert.True(await reader.ReadAsync(ct));
                        Assert.Equal(expectedRow, Enumerable.Range(0, reader.FieldCount)
                            .Select(index => reader.IsDBNull(index) ? null : reader.GetString(index)));
                    }

                    Assert.False(await reader.ReadAsync(ct));
                    return true;
                },
                CancellationToken);
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Theory]
    [InlineData(CsvFileEncoding.Windows1250, 0, ';', false)]
    [InlineData(CsvFileEncoding.Utf16Le, 2, ';', false)]
    [InlineData(CsvFileEncoding.Utf16Be, 2, ';', false)]
    [InlineData(CsvFileEncoding.Utf8, 0, '│', true)]
    public async Task Confirm_ShouldUseValidatedSchemaAndCreateOnlyOneJob(
        CsvFileEncoding fileEncoding,
        int skipLeadingLines,
        char delimiter,
        bool inferDialect)
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
            delimiter,
            fileEncoding,
            true,
            '"',
            '"',
            false,
            skipLeadingLines
        );

        var encoding = fileEncoding switch
        {
            CsvFileEncoding.Utf8 => Encoding.UTF8,
            CsvFileEncoding.Windows1250 => CodePagesEncodingProvider.Instance.GetEncoding(1250)!,
            CsvFileEncoding.Utf16Le => new UnicodeEncoding(false, true, true),
            CsvFileEncoding.Utf16Be => new UnicodeEncoding(true, true, true),
            _ => throw new ArgumentOutOfRangeException(nameof(fileEncoding))
        };

        var preamble = skipLeadingLines == 0 ? "" : "Sales report\r\nGenerated for review\n";
        var city = inferDialect ? $"Łódź{delimiter}centrum" : "Łódź";
        var text = preamble + $"Code{delimiter}City{delimiter}Amount\r\n"
            + $"001{delimiter}\"{city}\"{delimiter}10" + (inferDialect ? "\n" : "\r\n")
            + $"002{delimiter}Żary{delimiter}20\r\n";
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

        var session = await CreateSessionAsync(resourceOwnerId, configuration, bytes);
        var url = SessionUrl(session);

        try
        {
            var settings = new CsvPreviewConfigurationRequest(
                delimiter,
                fileEncoding,
                true,
                '"',
                '"',
                false,
                skipLeadingLines
            );

            using var previewResponse = await PostAsync(
                resourceOwnerId,
                url + "/preview",
                new ImportSessionPreviewRequest(session.Revision, inferDialect ? null : settings)
            );
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);

            var preview = await previewResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(preview);
            Assert.False(preview.IsSchemaOnly);
            Assert.Equal(skipLeadingLines, preview.Configuration.SkipLeadingLines);
            Assert.Equal("001", preview.Rows[0][0]);
            Assert.Equal(city, preview.Rows[0][1]);
            Assert.Equal(delimiter, preview.Configuration.Delimiter);

            var confirmation = new ConfirmImportSessionRequest(preview.Revision, "Custom name");

            using var premature = await PostAsync(resourceOwnerId, url + "/confirm", confirmation);
            Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);

            using var invalid = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(preview.Revision, ["BIGINT", "BIGINT", "BIGINT"])
            );
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

            var foreignOwnerId = Guid.NewGuid();
            var validationRequest = new ImportSessionValidationRequest(
                preview.Revision,
                ["VARCHAR", "VARCHAR", "BIGINT"]
            );
            using var foreignValidation = await PostAsync(
                foreignOwnerId,
                url + "/validate",
                validationRequest
            );
            Assert.Equal(HttpStatusCode.NotFound, foreignValidation.StatusCode);

            using var validation = await PostAsync(resourceOwnerId, url + "/validate", validationRequest);
            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(validated);
            Assert.Equal(2, validated.Plan.ValidatedRowCount);
            Assert.Equal(skipLeadingLines, validated.Plan.Configuration.SkipLeadingLines);

            using var stale = await PostAsync(resourceOwnerId, url + "/confirm", confirmation);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var reconfiguredResponse = await PostAsync(
                resourceOwnerId,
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
                resourceOwnerId,
                url + "/confirm",
                confirmation with { ExpectedRevision = reconfigured.Revision }
            );
            Assert.Equal(HttpStatusCode.Conflict, unvalidated.StatusCode);

            using var revalidation = await PostAsync(
                resourceOwnerId,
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

            using var foreign = await PostAsync(foreignOwnerId, url + "/confirm", confirmation);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            var requests = await Task.WhenAll(
                PostAsync(resourceOwnerId, url + "/confirm", confirmation),
                PostAsync(resourceOwnerId, url + "/confirm", confirmation)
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
            Assert.Equal(ImportSourceFormat.Csv, job.SourceFormat);
            var storedPlan = Assert.IsType<DelimitedTextImportPlan>(job.Plan);

            Assert.Equal("VARCHAR", storedPlan.Columns[0].Type);
            Assert.Equal(skipLeadingLines, storedPlan.Configuration.SkipLeadingLines);
            Assert.Equal(fileEncoding, storedPlan.Configuration.Encoding);
            Assert.Equal(delimiter, storedPlan.Configuration.Delimiter);
            Assert.NotNull(storedPlan.ValidatedContentSha256);

            var dataset = await context.Datasets.SingleAsync(
                item => item.Id == result.DatasetId,
                CancellationToken
            );
            Assert.Equal("Custom name", dataset.Name);
            Assert.Equal(session.OwnerId, dataset.OwnerId);
            Assert.Equal(result.DatasetVersionId, dataset.CurrentVersionId);

            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );
            Assert.Equal(ImportSourceFormat.Csv, version.SourceFormat);
            Assert.Equal("source.csv", version.OriginalFileName);
            Assert.Equal(2, version.RowCount);
            Assert.Equal(3, version.ColumnCount);
            Assert.Equal(0, version.QualityIssueCount);
            Assert.Equal(bytes.Length, version.SourceFileSizeBytes);
            var parquetSize = await storage.ExecuteWithReadLeaseAsync(
                version.StorageKey!,
                (path, _) => Task.FromResult(new FileInfo(path).Length),
                CancellationToken
            );
            Assert.Equal(parquetSize, version.ParquetFileSizeBytes);
            Assert.Equal(job.CompletedAtUtc, dataset.LastUpdatedAtUtc);
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);

            Assert.True(await storage.ExistsAsync(session.SourceStorageKey, CancellationToken));

            await using (var original = await storage.OpenReadAsync(session.SourceStorageKey, CancellationToken))
            {
                using var buffer = new MemoryStream();
                await original.CopyToAsync(buffer, CancellationToken);
                Assert.Equal(bytes, buffer.ToArray());
            }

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
                    Assert.Equal(city, reader.GetString(1));
                    Assert.Equal(10L, reader.GetInt64(2));
                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal("002", reader.GetString(0));
                    Assert.Equal("Żary", reader.GetString(1));
                    Assert.Equal(20L, reader.GetInt64(2));
                    Assert.False(await reader.ReadAsync(ct));

                    return true;
                },
                CancellationToken
            );
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task Validate_ShouldRejectUnclosedQuoteAndPreventConfirmation()
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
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

        var session = await CreateSessionAsync(resourceOwnerId, configuration, bytes);
        var url = SessionUrl(session);

        try
        {
            using var validation = await PostAsync(
                resourceOwnerId,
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
                resourceOwnerId,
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
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task Validate_ShouldReportAllKnownWidthIssuesWithBoundedDetails()
    {
        var resourceOwnerId = Guid.NewGuid();

        var configuration = new DelimitedTextImportConfiguration(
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
            resourceOwnerId,
            configuration,
            Encoding.UTF8.GetBytes(csv.ToString())
        );

        var url = SessionUrl(session);

        try
        {
            using var validation = await PostAsync(
                resourceOwnerId,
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
                resourceOwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(session.Revision, "Invalid dataset")
            );

            Assert.Equal(HttpStatusCode.Conflict, confirmation.StatusCode);
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task ValidateAndConfirm_ShouldReplayAcceptedRepairsWithoutChangingSource()
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        var bytes = Encoding.UTF8.GetBytes(
            "Code;City;Amount\r\n"
            + "001;\"New\r\n\r\nYork\";10\r\n"
            + "002;Paris\r\n"
            + "003;Berlin;30;;\r\n"
            + "\r\n"
            + "Code;City;Amount\r\n"
            + "004;\"\";40\r\n"
            + "005;;\r\n"
            + "006"
        );

        var session = await CreateSessionAsync(resourceOwnerId, configuration, bytes);
        var url = SessionUrl(session);

        try
        {
            using var strict = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null)
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, strict.StatusCode);

            using (var problem = JsonDocument.Parse(
                await strict.Content.ReadAsStringAsync(CancellationToken)))
            {
                var diagnostics = problem.RootElement.GetProperty("diagnostics");

                Assert.Equal(2L, diagnostics.GetProperty("missingDataRecordCount").GetInt64());
                Assert.Equal(3L, diagnostics.GetProperty("missingDataFieldCount").GetInt64());
                Assert.Equal(1L, diagnostics.GetProperty("trimmableExtraFieldRecordCount").GetInt64());
                Assert.Equal(2L, diagnostics.GetProperty("trimmableExtraFieldCount").GetInt64());
                Assert.Equal(1L, diagnostics.GetProperty("blankDataRecordCount").GetInt64());
                Assert.Equal(1L, diagnostics.GetProperty("repeatedHeaderRecordCount").GetInt64());
            }

            var options = new CsvRepairOptions(
                PadMissingTrailingFields: true,
                TrimExtraEmptyTrailingFields: true,
                SkipBlankRecords: true,
                SkipRepeatedHeaders: true
            );

            using var validation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options)
            );

            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(validated);
            Assert.Equal(6, validated.Plan.ValidatedRowCount);
            Assert.Equal(options, validated.Plan.RepairOptions);

            var expectedSummary = new CsvRepairSummary(2, 3, 1, 2, 1, 1);

            Assert.Equal(expectedSummary, validated.Plan.RepairSummary);
            Assert.NotNull(validated.Diagnostics);
            Assert.True(validated.Diagnostics.IsComplete);

            var expectedPreparedCsv = "Code;City;Amount\n"
                + "001;\"New\r\n\r\nYork\";10\n"
                + "002;Paris;\n"
                + "003;Berlin;30\n"
                + "004;\"\";40\n"
                + "005;;\n"
                + "006;;";

            var expectedHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(expectedPreparedCsv))
            );

            Assert.Equal(expectedHash, validated.Plan.ValidatedContentSha256);

            // A failed attempt to turn off repairs must not replace the previously
            // validated plan, nor advance its revision.
            using var rejectedRevalidation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    validated.Revision,
                    null,
                    new CsvRepairOptions()
                )
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedRevalidation.StatusCode);

            using var confirmation = await PostAsync(
                resourceOwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Repaired CSV")
            );

            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);

            var result = await confirmation.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(result);

            await using (var processingScope = _fixture.Services.CreateAsyncScope())
            {
                var processor = processingScope.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            await using var verification = _fixture.Services.CreateAsyncScope();
            var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = verification.ServiceProvider.GetRequiredService<LocalFileStorage>();

            var job = await context.ImportJobs.SingleAsync(
                item => item.Id == result.ImportJobId,
                CancellationToken
            );
            Assert.Equal(ImportJobStatus.Completed, job.Status);
            Assert.NotNull(job.Plan);
            var storedPlan = Assert.IsType<DelimitedTextImportPlan>(job.Plan);

            Assert.Equal(options, storedPlan.RepairOptions);
            Assert.Equal(expectedSummary, storedPlan.RepairSummary);
            Assert.Equal(expectedHash, storedPlan.ValidatedContentSha256);

            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(6, version.RowCount);
            Assert.Equal(3, version.ColumnCount);

            await using (var original = await storage.OpenReadAsync(session.SourceStorageKey, CancellationToken))
            {
                using var buffer = new MemoryStream();
                await original.CopyToAsync(buffer, CancellationToken);
                Assert.Equal(bytes, buffer.ToArray());
            }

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
                    Assert.Equal(1L, reader.GetInt64(0));
                    Assert.Equal("New\r\n\r\nYork", reader.GetString(1));
                    Assert.Equal(10L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(2L, reader.GetInt64(0));
                    Assert.Equal("Paris", reader.GetString(1));
                    Assert.True(reader.IsDBNull(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(3L, reader.GetInt64(0));
                    Assert.Equal("Berlin", reader.GetString(1));
                    Assert.Equal(30L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(4L, reader.GetInt64(0));
                    Assert.Equal("", reader.GetString(1));
                    Assert.Equal(40L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(5L, reader.GetInt64(0));
                    Assert.True(reader.IsDBNull(1));
                    Assert.True(reader.IsDBNull(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(6L, reader.GetInt64(0));
                    Assert.True(reader.IsDBNull(1));
                    Assert.True(reader.IsDBNull(2));

                    Assert.False(await reader.ReadAsync(ct));

                    return true;
                },
                CancellationToken
            );
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task ConfirmedImport_ShouldRejectChangedContentEvenWhenRepairCountsMatch()
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        var session = await CreateSessionAsync(
            resourceOwnerId,
            configuration,
            Encoding.UTF8.GetBytes("Code;City;Amount\n1;Paris\n2;Berlin;20\n")
        );
        var url = SessionUrl(session);

        try
        {
            using var validation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    session.Revision,
                    null,
                    new CsvRepairOptions(PadMissingTrailingFields: true)
                )
            );

            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(validated);
            Assert.NotNull(validated.Plan.ValidatedContentSha256);
            Assert.Equal(2, validated.Plan.ValidatedRowCount);
            Assert.Equal(new CsvRepairSummary(1, 1, 0, 0, 0, 0), validated.Plan.RepairSummary);

            using var confirmation = await PostAsync(
                resourceOwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Repaired CSV")
            );

            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);

            var result = await confirmation.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(result);

            // Simulate out-of-band source replacement, not a supported user operation.
            // Same row count, column count, byte length and repair summary; different value.
            await using (var replacementScope = _fixture.Services.CreateAsyncScope())
            {
                var storage = replacementScope.ServiceProvider.GetRequiredService<IFileStorage>();
                await storage.DeleteAsync(session.SourceStorageKey, CancellationToken);

                await using var changed = new MemoryStream(
                    Encoding.UTF8.GetBytes("Code;City;Amount\n1;Paris\n2;Berlin;90\n")
                );

                await storage.SaveAsync(session.SourceStorageKey, changed, CancellationToken);
            }

            await using (var processingScope = _fixture.Services.CreateAsyncScope())
            {
                var processor = processingScope.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            await using var verification = _fixture.Services.CreateAsyncScope();
            var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();

            var job = await context.ImportJobs.SingleAsync(
                item => item.Id == result.ImportJobId,
                CancellationToken
            );
            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );
            var dataset = await context.Datasets.SingleAsync(
                item => item.Id == result.DatasetId,
                CancellationToken
            );

            Assert.Equal(ImportJobStatus.Failed, job.Status);
            Assert.Equal(1L, job.AttemptNumber);
            Assert.Equal("The source does not match the validated import plan.", job.ErrorMessage);
            Assert.Equal(DatasetVersionStatus.Failed, version.Status);
            Assert.Null(version.StorageKey);
            Assert.Null(dataset.CurrentVersionId);
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Theory]
    [InlineData("Code;City;Amount\n", "999;Paris;20;extra\n", false, true)]
    [InlineData("Code;City;Amount\n", "999;Paris;20;\"\"\n", false, true)]
    [InlineData("Code;City;Amount\n", "999;Paris;20; \n", false, true)]
    [InlineData("Code;City\n", "", true, true)]
    [InlineData("Code;City;Amount\n", "999;\"unclosed;20", false, false)]
    public async Task Validate_ShouldNotHideUnresolvedIssuesAfterTheDiagnosticLimit(
        string header,
        string lastRecord,
        bool headerHasIssues,
        bool isComplete)
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        var csv = header + string.Concat(Enumerable.Repeat("001;Paris\n", 105)) + lastRecord;

        var session = await CreateSessionAsync(
            resourceOwnerId,
            configuration,
            Encoding.UTF8.GetBytes(csv)
        );
        var url = SessionUrl(session);

        try
        {
            var options = new CsvRepairOptions(true, true, true, true);

            using var validation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options)
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);

            using var problem = JsonDocument.Parse(
                await validation.Content.ReadAsStringAsync(CancellationToken)
            );

            var diagnostics = problem.RootElement.GetProperty("diagnostics");

            Assert.Equal(headerHasIssues, diagnostics.GetProperty("headerHasIssues").GetBoolean());
            Assert.Equal(isComplete, diagnostics.GetProperty("isComplete").GetBoolean());
            Assert.True(diagnostics.GetProperty("issuesTruncated").GetBoolean());
            Assert.Equal(105L, diagnostics.GetProperty("missingDataRecordCount").GetInt64());
            Assert.Equal(0L, diagnostics.GetProperty("trimmableExtraFieldRecordCount").GetInt64());
            Assert.Equal(1L, diagnostics.GetProperty("unresolvedIssueCount").GetInt64());
            Assert.Single(diagnostics.GetProperty("unresolvedIssues").EnumerateArray());

            using var confirmation = await PostAsync(
                resourceOwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(session.Revision, "Invalid dataset")
            );

            Assert.Equal(HttpStatusCode.Conflict, confirmation.StatusCode);
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task ValidateAndConfirm_ShouldReplayManualCorrectionsByOriginalRecordNumber()
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
            ';', CsvFileEncoding.Utf8, true, '"', '"', false
        );

        var bytes = Encoding.UTF8.GetBytes(
            "Code;City;Amount\r\n"
            + "001;Paris;10;extra\r\n"
            + "002;Rome;20;discard\r\n"
            + "003;30\r\n"
            + "004;Milan\r\n"
            + "005;\"New\r\nYork\";50"
        );
        var session = await CreateSessionAsync(resourceOwnerId, configuration, bytes);
        var url = SessionUrl(session);
        var options = new CsvRepairOptions(PadMissingTrailingFields: true);

        try
        {
            using var initial = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options)
            );
            Assert.Equal(HttpStatusCode.UnprocessableEntity, initial.StatusCode);

            using (var problem = JsonDocument.Parse(await initial.Content.ReadAsStringAsync(CancellationToken)))
            {
                var diagnostics = problem.RootElement.GetProperty("diagnostics");
                Assert.Equal(2L, diagnostics.GetProperty("unresolvedIssueCount").GetInt64());
                var issue = diagnostics.GetProperty("unresolvedIssues")[0];
                Assert.Equal(2L, issue.GetProperty("recordNumber").GetInt64());
                Assert.Equal("001;Paris;10;extra", issue.GetProperty("rawRecord").GetString());
                Assert.False(issue.GetProperty("rawRecordTruncated").GetBoolean());
            }

            var corrections = new CsvManualCorrectionRequest[]
            {
                new(2, false, "001;\"Paris;extra\";10"),
                new(3, true, null),
                new(4, false, "003;;30")
            };

            var invalidCorrections = new CsvManualCorrectionRequest[][]
            {
                [new(2, false, "001;Paris;10\n007;Oslo;70")],
                [new(99, true, null)],
                [new(6, true, null)]
            };

            foreach (var invalid in invalidCorrections)
            {
                using var rejection = await PostAsync(
                    resourceOwnerId,
                    url + "/validate",
                    new ImportSessionValidationRequest(session.Revision, null, options, invalid)
                );
                Assert.Equal(HttpStatusCode.UnprocessableEntity, rejection.StatusCode);
            }

            using var invalidHeader = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options, [new(1, true, null)])
            );
            Assert.Equal(HttpStatusCode.BadRequest, invalidHeader.StatusCode);

            using var validation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options, corrections)
            );
            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(validated);
            Assert.Equal(4, validated.Plan.ValidatedRowCount);
            Assert.Equal(new CsvRepairSummary(1, 1, 0, 0, 0, 0, 2, 1), validated.Plan.RepairSummary);
            Assert.Equal(3, validated.Plan.ManualCorrections.Count);
            Assert.Equal(0L, validated.Diagnostics!.UnresolvedIssueCount);
            Assert.Empty(validated.Diagnostics.UnresolvedIssues!);

            using var confirmation = await PostAsync(
                resourceOwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Manual CSV")
            );
            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);
            var result = await confirmation.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(
                JsonOptions,
                CancellationToken
            );
            Assert.NotNull(result);

            await using (var processing = _fixture.Services.CreateAsyncScope())
            {
                var processor = processing.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            await using var verification = _fixture.Services.CreateAsyncScope();
            var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = verification.ServiceProvider.GetRequiredService<LocalFileStorage>();
            var job = await context.ImportJobs.SingleAsync(item => item.Id == result.ImportJobId, CancellationToken);
            Assert.Equal(ImportJobStatus.Completed, job.Status);
            var storedPlan = Assert.IsType<DelimitedTextImportPlan>(job.Plan);

            Assert.Equal(
                validated.Plan.ManualCorrections.ToArray(),
                storedPlan.ManualCorrections.ToArray()
            );

            Assert.Equal(validated.Plan.RepairSummary, storedPlan.RepairSummary);
            Assert.Equal(
                validated.Plan.ValidatedContentSha256,
                storedPlan.ValidatedContentSha256
            );

            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(4, version.RowCount);

            await using (var original = await storage.OpenReadAsync(session.SourceStorageKey, CancellationToken))
            {
                using var buffer = new MemoryStream();
                await original.CopyToAsync(buffer, CancellationToken);
                Assert.Equal(bytes, buffer.ToArray());
            }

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
                    Assert.Equal(1L, reader.GetInt64(0));
                    Assert.Equal("Paris;extra", reader.GetString(1));
                    Assert.Equal(10L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(3L, reader.GetInt64(0));
                    Assert.True(reader.IsDBNull(1));
                    Assert.Equal(30L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(4L, reader.GetInt64(0));
                    Assert.Equal("Milan", reader.GetString(1));
                    Assert.True(reader.IsDBNull(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(5L, reader.GetInt64(0));
                    Assert.Equal("New\r\nYork", reader.GetString(1));
                    Assert.Equal(50L, reader.GetInt64(2));
                    Assert.False(await reader.ReadAsync(ct));

                    return true;
                },
                CancellationToken
            );
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task ValidateAndConfirm_ShouldReplayFragmentCorrectionsBeforeRecordRepairs()
    {
        var resourceOwnerId = Guid.NewGuid();

        var configuration = new DelimitedTextImportConfiguration(
            ';', CsvFileEncoding.Utf8, true, '"', '"', false, skipLeadingLines: 1
        );

        var prefix = "Code;City;Amount\r\n001;" + new string('a', 33000) + "😀;10\r\n";
        var firstFragment = "Pa\"ris";
        var secondFragment = "003;\"Berlin;30";
        var source = prefix + "002;" + firstFragment + ";20\r\n"
            + secondFragment + "\r\n004;Rome;40\r\n005;Milan\r\n";

        var firstOffset = source.IndexOf(firstFragment, StringComparison.Ordinal);
        var secondOffset = source.IndexOf(secondFragment, StringComparison.Ordinal);
        var bytes = Encoding.UTF8.GetBytes("Report title\r\n" + source);
        var session = await CreateSessionAsync(resourceOwnerId, configuration, bytes);
        var url = SessionUrl(session);
        var options = new CsvRepairOptions(PadMissingTrailingFields: true);

        try
        {
            using var initial = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options)
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, initial.StatusCode);

            using (var problem = JsonDocument.Parse(
                await initial.Content.ReadAsStringAsync(CancellationToken)))
            {
                var diagnostics = problem.RootElement.GetProperty("diagnostics");
                var issue = diagnostics.GetProperty("unresolvedIssues")[0];

                Assert.False(diagnostics.GetProperty("isComplete").GetBoolean());
                Assert.Equal("UnexpectedQuote", issue.GetProperty("kind").GetString());
                Assert.Equal(prefix.Length, issue.GetProperty("rawRecordStartOffset").GetInt64());
                Assert.Equal((long)firstOffset + 2, issue.GetProperty("errorOffset").GetInt64());
                Assert.Equal("002;Pa\"", issue.GetProperty("rawRecord").GetString());
            }

            using (var request = new HttpRequestMessage(
                HttpMethod.Get,
                url + $"/raw-preview?encoding=Utf8&skipLeadingLines=1&offset={firstOffset}"))
            {
                request.Headers.Add(TestAuthHandler.UserIdHeader, resourceOwnerId.ToString());

                using var response = await _fixture.Client.SendAsync(request, CancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);

                var preview = await response.Content.ReadFromJsonAsync<ImportSessionRawPreviewResponse>(
                    JsonOptions,
                    CancellationToken
                );

                Assert.NotNull(preview);
                Assert.Equal(firstOffset, preview.Offset);
                Assert.Equal(1, preview.SkipLeadingLines);
                Assert.Equal(source[firstOffset..], preview.Text);
            }

            var firstCorrection = new CsvFragmentCorrectionRequest(firstOffset, firstFragment, "Paris");

            using var partial = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    session.Revision,
                    null,
                    options,
                    FragmentCorrections: [firstCorrection]
                )
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, partial.StatusCode);

            using (var problem = JsonDocument.Parse(
                await partial.Content.ReadAsStringAsync(CancellationToken)))
            {
                var issue = problem.RootElement.GetProperty("diagnostics")
                    .GetProperty("unresolvedIssues")[0];

                Assert.Equal("UnclosedQuote", issue.GetProperty("kind").GetString());
                Assert.Equal((long)secondOffset - 1, issue.GetProperty("rawRecordStartOffset").GetInt64());
                Assert.Equal(secondOffset, issue.GetProperty("originalRawRecordStartOffset").GetInt64());
                Assert.Equal((long)secondOffset + 4, issue.GetProperty("originalErrorOffset").GetInt64());
                Assert.Equal("003;\"Berlin;30\r\n004;Rome;40\r\n005;Milan\r\n",
                    issue.GetProperty("rawRecord").GetString());
            }

            var secondCorrection = new CsvFragmentCorrectionRequest(
                secondOffset,
                secondFragment,
                "003;\"Berlin\";30"
            );

            using var mismatched = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    session.Revision,
                    null,
                    options,
                    FragmentCorrections: [firstCorrection with { OriginalText = "xxxxxx" }]
                )
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatched.StatusCode);

            using var overlapping = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    session.Revision,
                    null,
                    options,
                    FragmentCorrections:
                    [
                        firstCorrection,
                        new(firstOffset + 1, "a", "b")
                    ]
                )
            );

            Assert.Equal(HttpStatusCode.BadRequest, overlapping.StatusCode);

            using var validation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    session.Revision,
                    null,
                    options,
                    FragmentCorrections: [secondCorrection, firstCorrection]
                )
            );

            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(validated);
            Assert.Equal(5, validated.Plan.ValidatedRowCount);
            Assert.Equal(2, validated.Plan.FragmentCorrections.Count);
            Assert.Equal(new CsvRepairSummary(1, 1, 0, 0, 0, 0, FragmentCorrectionCount: 2),
                validated.Plan.RepairSummary);
            Assert.Equal(0L, validated.Diagnostics!.UnresolvedIssueCount);

            using var confirmation = await PostAsync(
                resourceOwnerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Repaired CSV")
            );

            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);

            var result = await confirmation.Content.ReadFromJsonAsync<ImportCsvDatasetResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(result);

            await using (var processing = _fixture.Services.CreateAsyncScope())
            {
                var processor = processing.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            await using var verification = _fixture.Services.CreateAsyncScope();
            var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = verification.ServiceProvider.GetRequiredService<LocalFileStorage>();

            var job = await context.ImportJobs.SingleAsync(
                item => item.Id == result.ImportJobId,
                CancellationToken
            );

            Assert.Equal(ImportJobStatus.Completed, job.Status);
            var storedPlan = Assert.IsType<DelimitedTextImportPlan>(job.Plan);

            Assert.Equal(
                validated.Plan.FragmentCorrections.ToArray(),
                storedPlan.FragmentCorrections.ToArray()
            );

            Assert.Equal(
                validated.Plan.ValidatedContentSha256,
                storedPlan.ValidatedContentSha256
            );

            Assert.Equal(validated.Plan.RepairSummary, storedPlan.RepairSummary);

            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );

            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(5, version.RowCount);

            await using (var original = await storage.OpenReadAsync(session.SourceStorageKey, CancellationToken))
            {
                using var buffer = new MemoryStream();
                await original.CopyToAsync(buffer, CancellationToken);
                Assert.Equal(bytes, buffer.ToArray());
            }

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
                    Assert.Equal(1L, reader.GetInt64(0));
                    Assert.Equal(new string('a', 33000) + "😀", reader.GetString(1));
                    Assert.Equal(10L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(2L, reader.GetInt64(0));
                    Assert.Equal("Paris", reader.GetString(1));
                    Assert.Equal(20L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(3L, reader.GetInt64(0));
                    Assert.Equal("Berlin", reader.GetString(1));
                    Assert.Equal(30L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(4L, reader.GetInt64(0));
                    Assert.Equal("Rome", reader.GetString(1));
                    Assert.Equal(40L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(5L, reader.GetInt64(0));
                    Assert.Equal("Milan", reader.GetString(1));
                    Assert.True(reader.IsDBNull(2));
                    Assert.False(await reader.ReadAsync(ct));

                    return true;
                },
                CancellationToken
            );
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Fact]
    public async Task Validate_ShouldSuggestRepeatedHeaderRemovalEvenWhenConversionFails()
    {
        var resourceOwnerId = Guid.NewGuid();
        var configuration = new DelimitedTextImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        var session = await CreateSessionAsync(
            resourceOwnerId,
            configuration,
            Encoding.UTF8.GetBytes("Code;City;Amount\n1;Paris;10\nCode;City;Amount\n2;Berlin;20\n")
        );
        var url = SessionUrl(session);

        try
        {
            using var strict = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null)
            );

            Assert.Equal(HttpStatusCode.UnprocessableEntity, strict.StatusCode);

            using (var problem = JsonDocument.Parse(
                await strict.Content.ReadAsStringAsync(CancellationToken)))
            {
                var diagnostics = problem.RootElement.GetProperty("diagnostics");

                Assert.False(diagnostics.GetProperty("hasIssues").GetBoolean());
                Assert.Equal(1L, diagnostics.GetProperty("repeatedHeaderRecordCount").GetInt64());
            }

            var options = new CsvRepairOptions(SkipRepeatedHeaders: true);

            using var validation = await PostAsync(
                resourceOwnerId,
                url + "/validate",
                new ImportSessionValidationRequest(session.Revision, null, options)
            );

            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content.ReadFromJsonAsync<ImportSessionValidationResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(validated);
            Assert.Equal(2, validated.Plan.ValidatedRowCount);
            Assert.Equal(1L, validated.Plan.RepairSummary!.SkippedRepeatedHeaderCount);
        }
        finally
        {
            await CleanupSessionAsync(session);
        }
    }

    [Theory]
    [InlineData("\r\n", "\n", "", false, true)]
    [InlineData("\n", "\r\n", "\r", true, true)]
    [InlineData("\r\n", "\r\n", "\r\n", false, true)]
    public async Task ValidateAndConfirm_ShouldPreserveValuesWhenNormalizingRecordTerminators(
        string headerTerminator,
        string firstTerminator,
        string lastTerminator,
        bool padMissingFields,
        bool shouldNormalize)
    {
        var ownerId = Guid.NewGuid();

        var configuration = new DelimitedTextImportConfiguration(
            ';',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );

        const string header = "Code;City;Amount";
        const string city = "New\r\nYork\nManhattan";

        var firstRecord = $"1;\"{city}\";10";
        var lastRecord = padMissingFields
            ? "2;Paris"
            : "2;Paris;20";

        var csv = header + headerTerminator
            + firstRecord + firstTerminator
            + lastRecord + lastTerminator;

        var bytes = Encoding.UTF8.GetBytes(csv);

        var session = await CreateSessionAsync(
            ownerId,
            configuration,
            bytes
        );

        var url = SessionUrl(session);

        try
        {
            var options = new CsvRepairOptions(
                PadMissingTrailingFields: padMissingFields
            );

            using var validation = await PostAsync(
                ownerId,
                url + "/validate",
                new ImportSessionValidationRequest(
                    session.Revision,
                    ["BIGINT", "VARCHAR", "BIGINT"],
                    options
                )
            );

            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);

            var validated = await validation.Content
                .ReadFromJsonAsync<ImportSessionValidationResponse>(
                    JsonOptions,
                    CancellationToken
                );

            Assert.NotNull(validated);
            Assert.Equal(2, validated.Plan.ValidatedRowCount);

            var expectedSummary = new CsvRepairSummary(
                padMissingFields ? 1 : 0,
                padMissingFields ? 1 : 0,
                0, 0, 0, 0
            );

            Assert.Equal(expectedSummary, validated.Plan.RepairSummary);

            var expectedPreparedCsv =
                header + ExpectedTerminator(headerTerminator)
                + firstRecord + ExpectedTerminator(firstTerminator)
                + (padMissingFields ? lastRecord + ";" : lastRecord)
                + ExpectedTerminator(lastTerminator);

            var expectedHash = Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(expectedPreparedCsv)
                )
            );

            Assert.Equal(
                expectedHash,
                validated.Plan.ValidatedContentSha256
            );

            using var confirmation = await PostAsync(
                ownerId,
                url + "/confirm",
                new ConfirmImportSessionRequest(
                    validated.Revision,
                    "Mixed terminators"
                )
            );

            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);

            var result = await confirmation.Content
                .ReadFromJsonAsync<ImportCsvDatasetResponse>(
                    JsonOptions,
                    CancellationToken
                );

            Assert.NotNull(result);

            await using (var processing = _fixture.Services.CreateAsyncScope())
            {
                var processor = processing.ServiceProvider
                    .GetRequiredService<ImportJobProcessor>();

                Assert.True(
                    await processor.ProcessNextAsync(CancellationToken)
                );
            }

            await using var verification = _fixture.Services.CreateAsyncScope();

            var context = verification.ServiceProvider
                .GetRequiredService<AppDbContext>();

            var storage = verification.ServiceProvider
                .GetRequiredService<LocalFileStorage>();

            var version = await context.DatasetVersions.SingleAsync(
                item => item.Id == result.DatasetVersionId,
                CancellationToken
            );

            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(2, version.RowCount);
            Assert.Equal(3, version.ColumnCount);

            await storage.ExecuteWithReadLeaseAsync(
                version.StorageKey!,
                async (path, ct) =>
                {
                    await using var connection =
                        new DuckDBConnection("DataSource=:memory:");

                    await connection.OpenAsync(ct);

                    await using var command = connection.CreateCommand();

                    command.CommandText =
                        "SELECT Code, City, Amount FROM read_parquet($path) ORDER BY Code";

                    command.Parameters.Add(
                        new DuckDBParameter("path", path)
                    );

                    await using var reader =
                        await command.ExecuteReaderAsync(ct);

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(1L, reader.GetInt64(0));
                    Assert.Equal(city, reader.GetString(1));
                    Assert.Equal(10L, reader.GetInt64(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(2L, reader.GetInt64(0));
                    Assert.Equal("Paris", reader.GetString(1));

                    if (padMissingFields)
                    {
                        Assert.True(reader.IsDBNull(2));
                    }
                    else
                    {
                        Assert.Equal(20L, reader.GetInt64(2));
                    }

                    Assert.False(await reader.ReadAsync(ct));

                    return true;
                },
                CancellationToken
            );

            await using var original = await storage.OpenReadAsync(
                session.SourceStorageKey,
                CancellationToken
            );

            using var buffer = new MemoryStream();

            await original.CopyToAsync(buffer, CancellationToken);

            Assert.Equal(bytes, buffer.ToArray());
        }
        finally
        {
            await CleanupSessionAsync(session);
        }

        string ExpectedTerminator(string terminator)
        {
            return shouldNormalize && terminator.Length > 0
                ? "\n"
                : terminator;
        }
    }

    private async Task<ImportSession> CreateSessionAsync(
        Guid resourceOwnerId,
        DelimitedTextImportConfiguration configuration,
        byte[] sourceBytes)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var now = DateTime.UtcNow;

        var session = new ImportSession(
            resourceOwnerId,
            ImportSourceFormat.Csv,
            "source.csv",
            sourceBytes.LongLength,
            now,
            TimeSpan.FromHours(24)
        );

        session.MarkReady(now);
        session.SetPreview(new DelimitedTextImportPlan(configuration, new CsvImportColumn[]
        {
            new("Code", "BIGINT"),
            new("City", "VARCHAR"),
            new("Amount", "BIGINT")
        }), now);

        context.ImportSessions.Add(session);
        await context.SaveChangesAsync(CancellationToken);

        await using var source = new MemoryStream(sourceBytes);
        await storage.SaveAsync(session.SourceStorageKey, source, CancellationToken);

        return session;
    }

    private async Task<T> GetJsonAsync<T>(Guid ownerId, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions, CancellationToken));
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

    private static string SessionUrl(ImportSession session)
    {
        return $"/datasets/import-sessions/{session.Id}";
    }

    private async Task CleanupSessionAsync(ImportSession session)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IImportSessionLifecycleStore>();
        var status = await sessions.CancelAsync(session.Id, session.OwnerId, CancellationToken);
        if (status is CancelImportSessionResult.AlreadyConfirmed)
        {
            var datasets = scope.ServiceProvider.GetRequiredService<IDatasetDeletionStore>();
            await datasets.DeleteAsync(session.DatasetId, session.OwnerId, CancellationToken);
        }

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
