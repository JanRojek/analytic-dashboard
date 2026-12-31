using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed partial class ImportSessionPreviewTests : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public ImportSessionPreviewTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(512, HttpStatusCode.OK)]
    [InlineData(513, HttpStatusCode.UnprocessableEntity)]
    public async Task Preview_ShouldEnforceColumnLimit(int width, HttpStatusCode expected)
    {
        var owner = Guid.NewGuid();
        var header = string.Join(',', Enumerable.Range(1, width).Select(i => $"Column{i}"));
        var values = string.Join(',', Enumerable.Repeat("1", width));

        try
        {
            var session = await UploadAsync(owner, Encoding.UTF8.GetBytes($"{header}\n{values}\n"));
            using var response = await PreviewAsync(owner, PreviewUrl(session),
                new ImportSessionPreviewRequest(session.Revision,
                    new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, true, '"', '"', false)));
            Assert.Equal(expected, response.StatusCode);
            if (expected == HttpStatusCode.OK)
            {
                var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                    JsonOptions, CancellationToken);
                Assert.Equal(width, preview!.Columns.Count);
            }
            else
            {
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
                Assert.Equal("TooManyColumns", problem.GetProperty("code").GetString());
            }
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task Preview_ShouldDetectDialectAndPreserveMultilineValues()
    {
        var resourceOwnerId = Guid.NewGuid();

        var bytes = Encoding.UTF8.GetBytes(
            "Name;Amount;Note\r\nAlice;10;\"hello;world\"\r\nBob;20;\"line1\nline2\"\r\n"
        );


        try
        {
            var session = await UploadAsync(resourceOwnerId, bytes);
            var url = PreviewUrl(session);

            var body = new ImportSessionPreviewRequest(session.Revision, null);

            using var response = await PreviewAsync(resourceOwnerId, url, body);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(preview);
            Assert.Equal(session.Revision + 1, preview.Revision);
            Assert.Equal(';', preview.Configuration.Delimiter);
            Assert.True(preview.Configuration.HasHeader);
            Assert.True(preview.EncodingWasInferred);
            Assert.Equal(CsvFileEncoding.Utf8, preview.Configuration.Encoding);
            Assert.Equal(new[] { "Name", "Amount", "Note" }, preview.Columns.Select(column => column.Name));
            Assert.Equal("BIGINT", preview.Columns[1].SuggestedType);
            Assert.Equal("hello;world", preview.Rows[0][2]);
            Assert.Equal("line1\nline2", preview.Rows[1][2]);
            Assert.False(preview.HasTruncatedValues);

            using var foreignResponse = await PreviewAsync(
                Guid.NewGuid(),
                url,
                new ImportSessionPreviewRequest(preview.Revision, null)
            );

            Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);
        }
        finally
        {
            await CleanupSessionsAsync(resourceOwnerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldReconfigureEncodingWithoutChangingSourceOrAcceptingStaleRevision()
    {
        var resourceOwnerId = Guid.NewGuid();

        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;
        var bytes = encoding.GetBytes("Code;City;Value\n001;Łódź;\"\"\n002;Żary;\n");


        try
        {
            var session = await UploadAsync(resourceOwnerId, bytes);
            var url = PreviewUrl(session);

            var configuration = new CsvPreviewConfigurationRequest(
                ';',
                CsvFileEncoding.Windows1250,
                true,
                '"',
                '"',
                true
            );

            using var response = await PreviewAsync(
                resourceOwnerId,
                url,
                new ImportSessionPreviewRequest(session.Revision, configuration)
            );

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(preview);
            Assert.False(preview.EncodingWasInferred);
            Assert.Equal("001", preview.Rows[0][0]);
            Assert.Equal("Łódź", preview.Rows[0][1]);
            Assert.Equal("", preview.Rows[0][2]);
            Assert.Null(preview.Rows[1][2]);
            Assert.All(preview.Columns, column => Assert.Equal("VARCHAR", column.ImportType));

            using var staleResponse = await PreviewAsync(
                resourceOwnerId,
                url,
                new ImportSessionPreviewRequest(session.Revision, null)
            );

            Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);

            using var reconfiguredResponse = await PreviewAsync(
                resourceOwnerId,
                url,
                new ImportSessionPreviewRequest(
                    preview.Revision,
                    configuration with { HasHeader = false }
                )
            );

            Assert.Equal(HttpStatusCode.OK, reconfiguredResponse.StatusCode);

            var reconfigured = await reconfiguredResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(reconfigured);
            Assert.Equal("Code", reconfigured.Rows[0][0]);
            Assert.Equal(preview.Revision + 1, reconfigured.Revision);

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();

            var stored = await context.ImportSessions.SingleAsync(
                item => item.Id == session.Id,
                CancellationToken
            );

            Assert.Equal(reconfigured.Configuration, stored.Configuration);
            Assert.Equal(reconfigured.Revision, stored.Revision);
            Assert.False(await context.Datasets.AnyAsync(
                dataset => dataset.Id == stored.DatasetId,
                CancellationToken
            ));

            await using var source = await storage.OpenReadAsync(
                stored.SourceStorageKey,
                CancellationToken
            );

            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer, CancellationToken);

            Assert.Equal(bytes, buffer.ToArray());
        }
        finally
        {
            await CleanupSessionsAsync(resourceOwnerId);
        }
    }

    [Fact]
    public async Task RawPreviewAndManualSchema_ShouldAllowDiagnosisWithoutAcceptingInvalidCsv()
    {
        var resourceOwnerId = Guid.NewGuid();
        const string text = "Id,Name,City\r\n1,Anna,Legnica,extra\r\n";


        try
        {
            var session = await UploadAsync(resourceOwnerId, Encoding.UTF8.GetBytes(text));
            var url = PreviewUrl(session);
            var sessionUrl = $"/datasets/import-sessions/{session.Id}";

            using var rawRequest = new HttpRequestMessage(HttpMethod.Get, sessionUrl + "/raw-preview");
            rawRequest.Headers.Add(TestAuthHandler.UserIdHeader, resourceOwnerId.ToString());

            using var rawResponse = await _fixture.Client.SendAsync(rawRequest, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);

            var raw = await rawResponse.Content.ReadFromJsonAsync<ImportSessionRawPreviewResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(raw);
            Assert.Equal(text, raw.Text);
            Assert.Equal(session.Revision, raw.Revision);
            Assert.False(raw.IsTruncated);
            Assert.True(raw.EncodingWasInferred);

            using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, sessionUrl + "/raw-preview");
            foreignRequest.Headers.Add(TestAuthHandler.UserIdHeader, Guid.NewGuid().ToString());

            using var foreign = await _fixture.Client.SendAsync(foreignRequest, CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            var configuration = new CsvPreviewConfigurationRequest(
                ',',
                CsvFileEncoding.Utf8,
                true,
                '"',
                '"',
                false
            );

            using var invalidSchema = await PreviewAsync(
                resourceOwnerId,
                url,
                new ImportSessionPreviewRequest(session.Revision, null, ["Id"])
            );
            Assert.Equal(HttpStatusCode.BadRequest, invalidSchema.StatusCode);

            using var previewResponse = await PreviewAsync(
                resourceOwnerId,
                url,
                new ImportSessionPreviewRequest(session.Revision, configuration, ["Id", "Id", null])
            );
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);

            var preview = await previewResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(preview);
            Assert.True(preview.IsSchemaOnly);
            Assert.Empty(preview.Rows);
            Assert.Equal(session.Revision + 1, preview.Revision);
            Assert.Equal(new[] { "Id", "Id_2", "Column_3" }, preview.Columns.Select(column => column.Name));
            Assert.All(preview.Columns, column => Assert.Equal("VARCHAR", column.ImportType));

            using var validation = CreateRequest(resourceOwnerId, sessionUrl + "/validate");
            validation.Content = JsonContent.Create(
                new ImportSessionValidationRequest(preview.Revision, null),
                options: JsonOptions
            );

            using var validationResponse = await _fixture.Client.SendAsync(validation, CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, validationResponse.StatusCode);

            using var problem = JsonDocument.Parse(await validationResponse.Content.ReadAsStringAsync(CancellationToken));
            Assert.Equal("csv_structural_issues", problem.RootElement.GetProperty("code").GetString());

            using var confirm = CreateRequest(resourceOwnerId, sessionUrl + "/confirm");
            confirm.Content = JsonContent.Create(
                new ConfirmImportSessionRequest(preview.Revision, "Invalid dataset"),
                options: JsonOptions
            );

            using var confirmation = await _fixture.Client.SendAsync(confirm, CancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, confirmation.StatusCode);
        }
        finally
        {
            await CleanupSessionsAsync(resourceOwnerId);
        }
    }

    [Fact]
    public async Task RawPreview_ShouldBoundTextAndRespectExplicitWindows1252Encoding()
    {
        var resourceOwnerId = Guid.NewGuid();
        var text = "Price,Name\n20,€" + new string('x', 40_000);
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(text);


        try
        {
            var session = await UploadAsync(resourceOwnerId, bytes);
            var url = $"/datasets/import-sessions/{session.Id}/raw-preview?encoding=Windows1252";

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add(TestAuthHandler.UserIdHeader, resourceOwnerId.ToString());

            using var response = await _fixture.Client.SendAsync(request, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var preview = await response.Content.ReadFromJsonAsync<ImportSessionRawPreviewResponse>(
                JsonOptions,
                CancellationToken
            );

            Assert.NotNull(preview);
            Assert.True(preview.IsTruncated);
            Assert.False(preview.EncodingWasInferred);
            Assert.Equal(CsvFileEncoding.Windows1252, preview.Encoding);
            Assert.Equal(text[..32_768], preview.Text);
            Assert.Equal(session.Revision, preview.Revision);
        }
        finally
        {
            await CleanupSessionsAsync(resourceOwnerId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_ShouldSupportMixedRecordTerminators(
        bool manualConfiguration)
    {
        var ownerId = Guid.NewGuid();

        var bytes = Encoding.UTF8.GetBytes(
            "Name;Amount;Note\r\n" +
            "Alice;10;\"hello;world\"\n" +
            "Bob;20;\"line1\r\nline2\"\r\n" +
            "Charlie;30;example\n"
        );

        try
        {
            var session = await UploadAsync(ownerId, bytes);

            var configuration = manualConfiguration
                ? new CsvPreviewConfigurationRequest(
                    ';',
                    CsvFileEncoding.Utf8,
                    true,
                    '"',
                    '"',
                    false
                )
                : null;

            var body = new ImportSessionPreviewRequest(
                session.Revision,
                configuration
            );

            using var response = await PreviewAsync(
                ownerId,
                PreviewUrl(session),
                body
            );

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var preview = await response.Content
                .ReadFromJsonAsync<ImportSessionPreviewResponse>(
                    JsonOptions,
                    CancellationToken
                );

            Assert.NotNull(preview);

            Assert.Equal(';', preview.Configuration.Delimiter);
            Assert.True(preview.Configuration.HasHeader);
            Assert.False(preview.IsSchemaOnly);

            Assert.Equal(3, preview.Rows.Count);
            Assert.Equal("hello;world", preview.Rows[0][2]);
            Assert.Equal("line1\r\nline2", preview.Rows[1][2]);
            Assert.Equal("example", preview.Rows[2][2]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }


    [Theory]
    [InlineData("\r")]
    [InlineData("")]
    public async Task Preview_ShouldNormalizeMixedTerminatorsWithManualColumnsAndSkippedLines(string finalTerminator)
    {
        var ownerId = Guid.NewGuid();
        const string prefix = "Name\tAmount\tNote\r\nAlice\t10\t";
        var firstRecord = prefix + new string('x', 65_535 - prefix.Length);
        const string multiline = "line1\r\nline2\nline3\rline4'x";
        var tail = "\r\nBob\t20\t'line1\r\nline2\nline3\rline4\\'x'\r"
            + "Charlie\t\t''\nDana\t40\t" + finalTerminator;
        const string preamble = "export metadata\r\n";
        var text = preamble + firstRecord + tail;
        byte[] bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)];

        try
        {
            var session = await UploadAsync(ownerId, bytes);
            var configuration = new CsvPreviewConfigurationRequest(
                '\t', CsvFileEncoding.Utf16Le, true, '\'', '\\', false, SkipLeadingLines: 1);

            using var response = await PreviewAsync(
                ownerId,
                PreviewUrl(session),
                new ImportSessionPreviewRequest(session.Revision, configuration, ["First", "Second", "Third"])
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.False(preview.IsSchemaOnly);
            Assert.Equal(new[] { "First", "Second", "Third" }, preview.Columns.Select(column => column.Name));
            Assert.Equal(4, preview.Rows.Count);
            Assert.Equal(multiline, preview.Rows[1][2]);
            Assert.Null(preview.Rows[2][1]);
            Assert.Equal("", preview.Rows[2][2]);
            Assert.Equal("Dana", preview.Rows[3][0]);
            Assert.Null(preview.Rows[3][2]);

            using var rawRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"/datasets/import-sessions/{session.Id}/raw-preview?offset={preamble.Length + firstRecord.Length}"
            );
            rawRequest.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
            using var rawResponse = await _fixture.Client.SendAsync(rawRequest, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);
            var raw = await rawResponse.Content.ReadFromJsonAsync<ImportSessionRawPreviewResponse>(
                JsonOptions, CancellationToken);
            Assert.NotNull(raw);
            Assert.Equal(tail, raw.Text);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("First,Second;Third\r\none,two;three\nfour,five;six\r")]
    [InlineData("Name;Note\r\nAlice;\"literal\"\nBob;\"another\"\r")]
    public async Task Preview_ShouldRejectAmbiguousMixedTerminators(string text)
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

            var configuration = new CsvPreviewConfigurationRequest(
                ';', CsvFileEncoding.Utf8, true, '"', '"', false);
            using var manualResponse = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, configuration));
            Assert.Equal(HttpStatusCode.OK, manualResponse.StatusCode);
            var preview = await manualResponse.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.False(preview.IsSchemaOnly);
            Assert.Equal(2, preview.Rows.Count);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldDetectNonstandardDialectFromBoundedMixedSample()
    {
        var ownerId = Guid.NewGuid();
        var text = "Name|Note\r\nAlice|'a|b\\'c'\nBob|'line1\r\nline2'\r"
            + string.Concat(Enumerable.Repeat($"Other|{new string('x', 600)}\n", 500));

        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.False(preview.IsSchemaOnly);
            Assert.Equal('|', preview.Configuration.Delimiter);
            Assert.Equal('\'', preview.Configuration.Quote);
            Assert.Equal('\\', preview.Configuration.Escape);
            Assert.True(preview.Configuration.HasHeader);
            Assert.Equal(100, preview.Rows.Count);
            Assert.Equal("a|b'c", preview.Rows[0][1]);
            Assert.Equal("line1\r\nline2", preview.Rows[1][1]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldNotReturnPartiallyNormalizedRowsAfterUnclosedQuote()
    {
        var ownerId = Guid.NewGuid();
        const string text = "Name;Amount\r\nAlice;10\nBob;20\r\nCharlie;\"unclosed\nDana;40";
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var automatic = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, automatic.StatusCode);

            var configuration = new CsvPreviewConfigurationRequest(
                ';', CsvFileEncoding.Utf8, true, '"', '"', false);
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session),
                new ImportSessionPreviewRequest(session.Revision, configuration, ["Name", "Amount"]));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.True(preview.IsSchemaOnly);
            Assert.Empty(preview.Rows);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }


    [Theory]
    [InlineData('^', false, false)]
    [InlineData('│', false, true)]
    [InlineData('+', false, false)]
    [InlineData('-', false, false)]
    [InlineData('~', true, true)]
    [InlineData('\'', true, false)]
    [InlineData(' ', true, false)]
    [InlineData('X', true, false)]
    public async Task Preview_ShouldReadCustomSeparators(char delimiter, bool manual, bool mixed)
    {
        var ownerId = Guid.NewGuid();
        var text = $"Name{delimiter}Value{delimiter}Amount\r\n"
            + $"Alice{delimiter}\"at 10:30{delimiter}with me\"{delimiter}10" + (mixed ? "\n" : "\r\n")
            + $"Bob{delimiter}tomorrow{delimiter}20\r\n";
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            var settings = manual
                ? new CsvPreviewConfigurationRequest(delimiter, CsvFileEncoding.Utf8, true, '"', '"', false)
                : null;
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, settings));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(delimiter, preview.Configuration.Delimiter);
            Assert.Equal($"at 10:30{delimiter}with me", preview.Rows[0][1]);
            Assert.Equal("tomorrow", preview.Rows[1][1]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_ShouldReadSingleColumnWithoutInventingDelimiter(bool manual)
    {
        var ownerId = Guid.NewGuid();
        const string text = "Note\r\n\"first,\r\nsecond\"\n\"\"\r09:30";
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            var settings = manual
                ? new CsvPreviewConfigurationRequest(null, CsvFileEncoding.Utf8, true, '"', '"', true)
                : null;
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, settings));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Null(preview.Configuration.Delimiter);
            Assert.Equal("Note", Assert.Single(preview.Columns).Name);
            Assert.Equal(new[] { "first,\r\nsecond", "", "09:30" }, preview.Rows.Select(row => Assert.Single(row)));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("Time\r\n09:30\n18:45\r", "09:30", true)]
    [InlineData("Date\r\n2026-12-17\n2026-12-18\r", "2026-12-17", true)]
    [InlineData("Price\r\n1,50\n2,75\r", "1,50", true)]
    [InlineData("Price\n1,50\n-2,75\n+3,25\n+4,25\n", "1,50", true)]
    [InlineData("Name\r\nJane Doe\nLos Angeles\r", "Jane Doe", true)]
    [InlineData("1,50\n-2,75\n+3,25\n", "", false)]
    [InlineData("Name;Value\r\nAlice;10\nBob;20;extra\r", "", false)]
    [InlineData("Title\r\nAlice^10\nBob^20\r", "", false)]
    public async Task Preview_ShouldDistinguishScalarValuesFromBrokenColumnWidths(string text, string firstValue, bool valid)
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity, response.StatusCode);
            if (valid)
            {
                var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(
                    JsonOptions, CancellationToken);
                Assert.NotNull(preview);
                Assert.Null(preview.Configuration.Delimiter);
                Assert.Equal(firstValue, Assert.Single(preview.Rows[0]));
            }
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("\n", "\n", "\n")]
    [InlineData("\r\n", "\r\n", "\r\n")]
    [InlineData("\r\n", "\n", "\r")]
    public async Task Preview_ShouldRequireExplicitDelimiterForAmbiguousHeaderlessNumbers(
        string firstEnd, string secondEnd, string lastEnd)
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var text = $"1,2{firstEnd}3,4{secondEnd}5,6{lastEnd}";
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var automatic = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, automatic.StatusCode);

            var settings = new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, false, '"', '"', true);
            using var split = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, settings));
            Assert.Equal(HttpStatusCode.OK, split.StatusCode);
            var splitPreview = await split.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(splitPreview);
            Assert.False(splitPreview.Configuration.HasHeader);
            Assert.Equal(new[] { "1", "3", "5" }, splitPreview.Rows.Select(row => row[0]));
            Assert.Equal(new[] { "2", "4", "6" }, splitPreview.Rows.Select(row => row[1]));

            using var single = await PreviewAsync(ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(
                splitPreview.Revision, settings with { Delimiter = null }));
            Assert.Equal(HttpStatusCode.OK, single.StatusCode);
            var singlePreview = await single.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(singlePreview);
            Assert.Equal(new[] { "1,2", "3,4", "5,6" }, singlePreview.Rows.Select(row => Assert.Single(row)));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Preview_ShouldIgnoreQuotedSymbolsWhenShortlistingDialects(bool hasHeader)
    {
        var ownerId = Guid.NewGuid();
        const string value = "text, ±#@$%&*+=!?.Θ§¶¤¥†‡•→←↑↓≠≈«»‹›―×÷©®™😀";
        var text = (hasHeader ? "Note,Amount\r\n" : "") + $"\"{value}\",25\r\nclean,43\n";

        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(',', preview.Configuration.Delimiter);
            Assert.Equal(hasHeader, preview.Configuration.HasHeader);
            Assert.Equal(new[] { value, "25" }, preview.Rows[0]);
            Assert.Equal(new[] { "clean", "43" }, preview.Rows[1]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldInferAllNumericRowsWhenTheFieldCountIsUnambiguous()
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var session = await UploadAsync(ownerId, "1,2,3\r\n4,5,6\n7,8,9\r"u8.ToArray());
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.False(preview.Configuration.HasHeader);
            Assert.Equal(',', preview.Configuration.Delimiter);
            Assert.Equal(3, preview.Rows.Count);
            Assert.Equal(new[] { "1", "2", "3" }, preview.Rows[0]);
            Assert.Equal(new[] { "7", "8", "9" }, preview.Rows[2]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task PreviewAndValidation_ShouldPersistExplicitNullDelimiterButRejectOmission()
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var session = await UploadAsync(ownerId, "Note\n\"alpha, beta\"\nsecond\n"u8.ToArray());
            using var omitted = CreateRequest(ownerId, PreviewUrl(session));
            omitted.Content = JsonContent.Create(new
            {
                session.Revision,
                Configuration = new
                {
                    Encoding = CsvFileEncoding.Utf8,
                    HasHeader = true,
                    Quote = '"',
                    Escape = '"',
                    ImportAllColumnsAsText = true
                }
            }, options: JsonOptions);
            using var rejected = await _fixture.Client.SendAsync(omitted, CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

            var settings = new CsvPreviewConfigurationRequest(null, CsvFileEncoding.Utf8, true, '"', '"', true);
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, settings));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(session.Revision + 1, preview.Revision);

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var persisted = await context.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, CancellationToken);
            Assert.Null(Assert.IsType<DelimitedTextImportConfiguration>(persisted.Configuration).Delimiter);
            var previewPlan = Assert.IsType<DelimitedTextImportPlan>(persisted.Plan);
            Assert.Null(previewPlan.Configuration.Delimiter);
            Assert.Equal("Note", Assert.Single(previewPlan.Columns).Name);

            using var validate = CreateRequest(ownerId, $"/datasets/import-sessions/{session.Id}/validate");
            validate.Content = JsonContent.Create(new ImportSessionValidationRequest(preview.Revision, null), options: JsonOptions);
            using var validated = await _fixture.Client.SendAsync(validate, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, validated.StatusCode);

            persisted = await context.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == session.Id, CancellationToken);
            var validatedPlan = Assert.IsType<DelimitedTextImportPlan>(persisted.Plan);
            Assert.Null(validatedPlan.Configuration.Delimiter);
            Assert.Equal(2, validatedPlan.ValidatedRowCount);
            Assert.Matches("^[0-9A-Fa-f]{64}$", Assert.IsType<string>(validatedPlan.ValidatedContentSha256));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData(false, 500)]
    [InlineData(true, 120)]
    public async Task Preview_ShouldRequireExplicitEscapeWhenLateSyntaxChangesInterpretation(bool wideFirstRecord, int repeatCount)
    {
        var ownerId = Guid.NewGuid();
        var firstValue = wideFirstRecord ? "x;y" + new string('x', 300_000) : "x;y";
        var filler = wideFirstRecord ? "Other;regular\n" : $"Other;{new string('x', 600)}\n";
        var text = $"Name;Value\r\nAlice;\"{firstValue}\"\n"
            + string.Concat(Enumerable.Repeat(filler, repeatCount))
            + "Late;\"one\\\\two\"\n";
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("AmbiguousDialect", problem.GetProperty("code").GetString());
            var alternatives = problem.GetProperty("alternatives");
            Assert.Equal(@"one\\two", alternatives[0].GetProperty("rows")[0][1].GetString());
            Assert.Equal(@"one\two", alternatives[1].GetProperty("rows")[0][1].GetString());

            var settings = alternatives[1].GetProperty("configuration")
                .Deserialize<CsvPreviewConfigurationRequest>(JsonOptions);
            Assert.NotNull(settings);
            Assert.True(settings.HasHeader);
            using var manual = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, settings));
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
            var preview = await manual.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal('\\', preview.Configuration.Escape);
            Assert.Equal(firstValue[..Math.Min(firstValue.Length, 512)], preview.Rows[0][1]);

            var lateSettings = settings with { HasHeader = false, SkipLeadingLines = repeatCount + 2 };
            using var late = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(preview.Revision, lateSettings));
            Assert.Equal(HttpStatusCode.OK, late.StatusCode);
            var latePreview = await late.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(latePreview);
            Assert.Equal(new[] { "Late", "one\\two" }, Assert.Single(latePreview.Rows));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("Price", "1,50", "2,75", "1,50", "2,75")]
    [InlineData("Price", "1.50", "2.75", "1.50", "2.75")]
    [InlineData("Time", "09:30", "18:45:15", "09:30", "18:45:15")]
    [InlineData("Date", "2026-12-17", "2026-12-18", "2026-12-17", "2026-12-18")]
    [InlineData("Name", "Jane Doe", "Los Angeles", "Jane Doe", "Los Angeles")]
    [InlineData("Note", "\"Hello, world!\"", "\"First\r\nsecond?\"", "Hello, world!", "First\r\nsecond?")]
    public async Task Preview_ShouldInterpretOneColumnTheSameWayInSmallAndLargeFiles(
        string header, string first, string second, string expectedFirst, string expectedSecond)
    {
        var ownerId = Guid.NewGuid();
        try
        {
            foreach (var repeats in new[] { 1, 5_000 })
            {
                var text = "\uFEFF" + header + "\r\n" + string.Concat(Enumerable.Repeat($"{first}\n{second}\r\n", repeats));
                var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
                using var response = await PreviewAsync(
                    ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
                Assert.NotNull(preview);
                Assert.Null(preview.Configuration.Delimiter);
                Assert.Equal(header, Assert.Single(preview.Columns).Name);
                Assert.Equal(Math.Min(100, repeats * 2), preview.Rows.Count);
                Assert.Equal(expectedFirst, Assert.Single(preview.Rows[0]));
                Assert.Equal(expectedSecond, Assert.Single(preview.Rows[1]));
            }
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("1,50", "-2,75", "+3,25", false)]
    [InlineData("1.50", "-2.75", "+3.25", false)]
    [InlineData("1", "-2", "+3", false)]
    [InlineData("1,50", "-2,75", "+3,25", true)]
    [InlineData("1.50", "-2.75", "+3.25", true)]
    [InlineData("1", "-2", "+3", true)]
    public async Task Preview_ShouldReadSignedNumbersInOneColumn(
        string unsigned, string negative, string positive, bool signsAfterSample)
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var repeats = signsAfterSample ? 17_000 : 1;
            var prefix = string.Concat(Enumerable.Repeat(unsigned + "\n", repeats));
            var text = $"Price\n{prefix}{negative}\n{positive}\n";

            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Null(preview.Configuration.Delimiter);
            Assert.Equal("Price", Assert.Single(preview.Columns).Name);
            var expected = signsAfterSample ? Enumerable.Repeat(unsigned, 100) : new[] { unsigned, negative, positive };
            Assert.Equal(expected, preview.Rows.Select(row => Assert.Single(row)));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("Price", "1,50", "unexpected,field")]
    [InlineData("Time", "09:30", "unexpected:field")]
    [InlineData("Name", "Jane Doe", "First,Second")]
    [InlineData("Name", "Jane Doe", "First+Second")]
    [InlineData("Name", "Jane Doe", "First-Second")]
    [InlineData("Name", "Jane Doe", "First|Second\nThird|Fourth")]
    [InlineData("Note", "\"rain, then sun\"", "\"one\\\\two\"")]
    [InlineData("Note", "\"rain, then sun\"", "\"unterminated")]
    public async Task Preview_ShouldRejectChangedSingleColumnDialectAfterSample(string header, string value, string tail)
    {
        var ownerId = Guid.NewGuid();
        try
        {
            var text = header + "\n" + string.Concat(Enumerable.Repeat(value + "\n", 8_000)) + tail + "\n";
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Validation_ShouldCheckIncorrectFieldCountBeyondAutomaticPreview()
    {
        var ownerId = Guid.NewGuid();
        var text = "Name;Value\nAlice;\"x;y\"\n"
            + string.Concat(Enumerable.Repeat($"Other;{new string('x', 600)}\n", 500))
            + "Late;value;extra\n";

        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(new[] { "Alice", "x;y" }, preview.Rows[0]);

            using var validate = CreateRequest(ownerId, $"/datasets/import-sessions/{session.Id}/validate");
            validate.Content = JsonContent.Create(new ImportSessionValidationRequest(preview.Revision, null), options: JsonOptions);
            using var validated = await _fixture.Client.SendAsync(validate, CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, validated.StatusCode);
            using var problem = JsonDocument.Parse(await validated.Content.ReadAsStringAsync(CancellationToken));
            Assert.Equal("csv_structural_issues", problem.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_ShouldReportByteLimitWithoutReturningOnlySchema(bool manualColumns)
    {
        var ownerId = Guid.NewGuid();
        var text = "Id,Note\n1,private-" + new string('é', 1_000_000) + "\n";
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            var settings = manualColumns
                ? new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, true, '"', '"', true)
                : null;
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session),
                new ImportSessionPreviewRequest(session.Revision, settings, manualColumns ? ["Id", "Note"] : null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(CancellationToken));
            Assert.Equal("RecordTooLarge", error.RootElement.GetProperty("code").GetString());
            Assert.Equal("A record exceeds the maximum supported record size of 2,000,000 bytes. "
                         + "The limit is measured in bytes, not characters. "
                         + "Record terminators can affect the maximum accepted length.",
                error.RootElement.GetProperty("detail").GetString());
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldReadUniformDataWhenTheFirstRowExtendsPastTheDialectSample()
    {
        var ownerId = Guid.NewGuid();
        var text = "Id,Note\n1," + new string('x', 300_000) + "\n";
        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(',', preview.Configuration.Delimiter);
            Assert.Equal(new string('x', 512), Assert.Single(preview.Rows)[1]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData("\n", "\n", 300_000)]
    [InlineData("\r\n", "\r", 300_000)]
    [InlineData("\r\n", "\r", 1_999_950)]
    public async Task Preview_ShouldReadCompleteWideFirstRecordWithoutHeaders(
        string firstEnd, string secondEnd, int length)
    {
        var ownerId = Guid.NewGuid();
        var text = $"001,\"start\r\n{new string('x', length)}\",25{firstEnd}"
            + $"002,\"next\n{new string('y', length)}\",43{secondEnd}003,tail,12";

        try
        {
            var session = await UploadAsync(ownerId, Encoding.UTF8.GetBytes(text));
            using var response = await PreviewAsync(
                ownerId, PreviewUrl(session), new ImportSessionPreviewRequest(session.Revision, null));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(',', preview.Configuration.Delimiter);
            Assert.False(preview.Configuration.HasHeader);
            Assert.True(preview.HasTruncatedValues);
            Assert.Equal(new[] { "001", "start\r\n" + new string('x', 505), "25" }, preview.Rows[0]);
            Assert.Equal(new[] { "002", "next\n" + new string('y', 507), "43" }, preview.Rows[1]);
            Assert.Equal(new[] { "003", "tail", "12" }, preview.Rows[2]);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_ShouldOfferDifferentDecodingsWithoutPersistingAGuess(bool late)
    {
        var owner = Guid.NewGuid();
        var prefix = "id,name\n" + (late ? string.Concat(Enumerable.Repeat("1,abc\n", 11000)) : "");
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(
            prefix + "2,España\n3,Jalapeño\n");
        try
        {
            var session = await UploadAsync(owner, bytes);
            using var ambiguous = await PreviewAsync(owner, PreviewUrl(session), new(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, ambiguous.StatusCode);
            var problem = await ambiguous.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("AmbiguousEncoding", problem.GetProperty("code").GetString());
            var choices = problem.GetProperty("alternatives");
            Assert.Equal("Windows1250", choices[0].GetProperty("encoding").GetString());
            Assert.Contains("Espańa", choices[0].GetProperty("text").GetString());
            Assert.Equal("Windows1252", choices[1].GetProperty("encoding").GetString());
            Assert.Contains("Jalapeño", choices[1].GetProperty("text").GetString());

            using var invalid = await PreviewAsync(owner, PreviewUrl(session),
                new(session.Revision, null, Encoding: CsvFileEncoding.Utf8));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            var error = await invalid.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Contains($"byte {prefix.Length + 7}", error.GetProperty("detail").GetString());

            using var selected = await PreviewAsync(owner, PreviewUrl(session),
                new(session.Revision, null, Encoding: CsvFileEncoding.Windows1252));
            selected.EnsureSuccessStatusCode();
            var preview = await selected.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.False(preview.EncodingWasInferred);
            Assert.Equal(CsvFileEncoding.Windows1252, preview.Configuration.Encoding);
            Assert.Equal(',', preview.Configuration.Delimiter);
            Assert.Equal(session.Revision + 1, preview.Revision);
            if (!late)
            {
                Assert.Equal("España", preview.Rows[0][1]);
                Assert.Equal("Jalapeño", preview.Rows[1][1]);
            }
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task Preview_ShouldNotPersistAnEncodingGuessForMixedBytes()
    {
        var owner = Guid.NewGuid();
        try
        {
            byte[] bytes = [.. "id,name\n1,"u8, 0xC2, 0xA9, 0xE9, (byte)'\n'];
            var session = await UploadAsync(owner, bytes);
            using var ambiguous = await PreviewAsync(owner, PreviewUrl(session), new(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, ambiguous.StatusCode);
            var problem = await ambiguous.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("AmbiguousEncoding", problem.GetProperty("code").GetString());
            Assert.Contains("mixed encodings", problem.GetProperty("detail").GetString());

            using var selected = await PreviewAsync(owner, PreviewUrl(session),
                new(session.Revision, null, Encoding: CsvFileEncoding.Windows1252));
            selected.EnsureSuccessStatusCode();
            var preview = await selected.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(session.Revision + 1, preview.Revision);
            Assert.False(preview.EncodingWasInferred);
            Assert.Equal("Â©é", preview.Rows[0][1]);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task Preview_ShouldShowBothInterpretationsOfAmbiguousNumbers()
    {
        var owner = Guid.NewGuid();
        try
        {
            var session = await UploadAsync(owner, "1,2\n3,4\n5,6\n"u8.ToArray());
            using var response = await PreviewAsync(owner, PreviewUrl(session), new(session.Revision, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("AmbiguousDialect", problem.GetProperty("code").GetString());
            var alternatives = problem.GetProperty("alternatives");
            Assert.Equal(2, alternatives.GetArrayLength());
            Assert.Equal("2", alternatives[0].GetProperty("rows")[0][1].GetString());
            Assert.Equal("1,2", alternatives[1].GetProperty("rows")[0][0].GetString());
            Assert.False(alternatives[1].GetProperty("configuration").GetProperty("hasHeader").GetBoolean());
            var configuration = alternatives[1].GetProperty("configuration")
                .Deserialize<CsvPreviewConfigurationRequest>(JsonOptions);
            using var selected = await PreviewAsync(owner, PreviewUrl(session), new(session.Revision, configuration));
            selected.EnsureSuccessStatusCode();
            var preview = await selected.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal("5,6", preview.Rows[2][0]);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    private async Task CleanupSessionsAsync(Guid resourceOwnerId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sessions = scope.ServiceProvider.GetRequiredService<IImportSessionLifecycleStore>();
        var sessionIds = await context.ImportSessions
            .Where(session => session.OwnerId == resourceOwnerId)
            .Select(session => session.Id)
            .ToListAsync(CancellationToken);

        foreach (var sessionId in sessionIds)
        {
            await sessions.CancelAsync(sessionId, resourceOwnerId, CancellationToken);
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

    private async Task<ImportSessionResponse> UploadAsync(Guid resourceOwnerId, byte[] bytes)
    {
        using var request = CreateRequest(
            resourceOwnerId,
            $"/datasets/import-sessions/csv"
        );

        var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent(bytes), "file", "sales.csv");
        request.Content = multipart;

        using var response = await _fixture.Client.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<ImportSessionResponse>(
            JsonOptions,
            CancellationToken
        ))!;
    }

    private async Task<HttpResponseMessage> PreviewAsync(
        Guid ownerId,
        string url,
        ImportSessionPreviewRequest body)
    {
        using var request = CreateRequest(ownerId, url);
        request.Content = JsonContent.Create(body, options: JsonOptions);

        return await _fixture.Client.SendAsync(request, CancellationToken);
    }

    private static HttpRequestMessage CreateRequest(Guid ownerId, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);

        request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        request.Headers.Add("X-Aperture-Request", "fetch");

        return request;
    }

    private static string PreviewUrl(ImportSessionResponse session)
    {
        return $"/datasets/import-sessions/{session.Id}/preview";
    }
}
