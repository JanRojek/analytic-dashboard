using System.IO.Compression;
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

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class XlsxImportSessionTests : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public XlsxImportSessionTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Discover_ShouldPreserveFormatSheetOrderRangeAndRevision()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var bytes = CreateWorkbook(
                ("Hidden", SheetStateValues.Hidden, "<sheetData><row r=\"2\"><c r=\"B2\"><v>7</v></c></row></sheetData>"),
                ("Sales", null, """
                    <dimension ref="A1:XFD1048576"/>
                    <sheetData>
                        <row r="5"><c r="D5"><v>1</v></c></row>
                        <row r="7"><c r="G7"><v>2</v></c><c r="Z7"/></row>
                    </sheetData>
                    """),
                ("Internal", SheetStateValues.VeryHidden, "<sheetData/>")
            );

            var session = await UploadAsync(ownerId, bytes);

            Assert.Equal("XLSX", session.SourceFormat);
            Assert.Equal(ImportSessionStatus.Ready, session.Status);
            Assert.Equal(1L, session.Revision);
            Assert.Null(session.Configuration);
            Assert.Null(session.Plan);

            var url = $"/datasets/import-sessions/{session.Id}";
            var metadata = await GetAsync<XlsxWorkbookMetadataResponse>(ownerId, url + "/xlsx/worksheets");

            Assert.Equal(session.Revision, metadata.Revision);
            Assert.True(metadata.Uses1904DateSystem);
            Assert.Equal("Sales", metadata.SuggestedSheetName);
            Assert.Equal(
                [
                    new XlsxWorksheetInfo("Hidden", XlsxWorksheetVisibility.Hidden),
                    new XlsxWorksheetInfo("Sales", XlsxWorksheetVisibility.Visible),
                    new XlsxWorksheetInfo("Internal", XlsxWorksheetVisibility.VeryHidden)
                ],
                metadata.Worksheets
            );

            var range = await GetAsync<XlsxWorksheetRangeResponse>(ownerId, url + "/xlsx/range?sheetName=Sales");
            Assert.Equal("Sales", range.SheetName);
            Assert.Equal(session.Revision, range.Revision);
            Assert.Equal(new XlsxCellRange(5, 7, 4, 7), range.UsedRange);
            Assert.True(range.CanImportDetectedRange);

            var hidden = await GetAsync<XlsxWorksheetRangeResponse>(ownerId, url + "/xlsx/range?sheetName=Hidden");
            Assert.Equal(new XlsxCellRange(2, 2, 2, 2), hidden.UsedRange);

            foreach (var endpoint in new[] { "/xlsx/worksheets", "/xlsx/range?sheetName=Sales" })
            {
                using var foreignRequest = CreateRequest(HttpMethod.Get, url + endpoint, Guid.NewGuid());
                using var foreignResponse = await _fixture.Client.SendAsync(foreignRequest, CancellationToken);
                Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);
            }

            using var confirm = CreateRequest(HttpMethod.Post, url + "/confirm", ownerId);
            confirm.Content = JsonContent.Create(new ConfirmImportSessionRequest(session.Revision, "Sales"));
            using var confirmResponse = await _fixture.Client.SendAsync(confirm, CancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, confirmResponse.StatusCode);

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await context.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);

            Assert.Equal(ImportSourceFormat.Xlsx, stored.SourceFormat);
            Assert.EndsWith("/source.xlsx", stored.SourceStorageKey);
            Assert.Equal(session.Revision, stored.Revision);
            Assert.Null(stored.Configuration);
            Assert.Null(stored.Plan);
            Assert.False(await context.ImportJobs.AnyAsync(job =>
                job.DatasetVersionId == stored.DatasetVersionId, CancellationToken));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Discover_ShouldNotSuggestHiddenSheetOrTruncateWideRange()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var session = await UploadAsync(ownerId, CreateWorkbook(
                ("Empty", SheetStateValues.Hidden, "<sheetData/>"),
                ("Wide", SheetStateValues.VeryHidden, """
                    <sheetData><row r="1"><c r="A1"><v>1</v></c><c r="XFD1"><v>2</v></c></row></sheetData>
                    """)
            ));

            var url = $"/datasets/import-sessions/{session.Id}/xlsx";
            var metadata = await GetAsync<XlsxWorkbookMetadataResponse>(ownerId, url + "/worksheets");
            Assert.Null(metadata.SuggestedSheetName);

            var empty = await GetAsync<XlsxWorksheetRangeResponse>(ownerId, url + "/range?sheetName=Empty");
            Assert.Null(empty.UsedRange);
            Assert.False(empty.CanImportDetectedRange);

            var wide = await GetAsync<XlsxWorksheetRangeResponse>(ownerId, url + "/range?sheetName=Wide");
            Assert.Equal(new XlsxCellRange(1, 1, 1, XlsxCellRange.MaxColumns), wide.UsedRange);
            Assert.False(wide.CanImportDetectedRange);

            using var missingName = CreateRequest(HttpMethod.Get, url + "/range", ownerId);
            using var missingNameResponse = await _fixture.Client.SendAsync(missingName, CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, missingNameResponse.StatusCode);

            using var missingSheet = CreateRequest(HttpMethod.Get, url + "/range?sheetName=Unknown", ownerId);
            using var missingSheetResponse = await _fixture.Client.SendAsync(missingSheet, CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, missingSheetResponse.StatusCode);
            var problem = await missingSheetResponse.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("WorksheetNotFound", problem.GetProperty("code").GetString());
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Discover_ShouldReportWorksheetLimitInsteadOfInvalidWorkbook()
    {
        var owner = Guid.NewGuid();
        try
        {
            using var original = new MemoryStream(CreateWorkbook(("Sales", null, "<sheetData/>")));
            using var input = new ZipArchive(original, ZipArchiveMode.Read);
            using var buffer = new MemoryStream();
            using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in input.Entries)
                {
                    using var target = output.CreateEntry(entry.FullName, CompressionLevel.Fastest).Open();
                    if (!entry.FullName.Contains("/worksheets/", StringComparison.Ordinal))
                    {
                        using var data = entry.Open();
                        data.CopyTo(target);
                        continue;
                    }

                    const string start = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData/>";
                    const string end = "</worksheet>";
                    target.Write(Encoding.UTF8.GetBytes(start));
                    var spaces = new byte[64 * 1024];
                    Array.Fill(spaces, (byte)' ');
                    var remaining = 201326593 - start.Length - end.Length;
                    while (remaining > 0)
                    {
                        CancellationToken.ThrowIfCancellationRequested();
                        var length = Math.Min(remaining, spaces.Length);
                        target.Write(spaces, 0, length);
                        remaining -= length;
                    }

                    target.Write(Encoding.UTF8.GetBytes(end));
                }
            }

            var session = await UploadAsync(owner, buffer.ToArray());
            using var request = CreateRequest(HttpMethod.Get,
                $"/datasets/import-sessions/{session.Id}/xlsx/range?sheetName=Sales", owner);
            using var response = await _fixture.Client.SendAsync(request, CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("ResourceLimitExceeded", problem.GetProperty("code").GetString());
            var detail = problem.GetProperty("detail").GetString();
            Assert.Contains("Sales", detail);
            Assert.Contains("UTF-16", detail);
            Assert.Contains(201326592.ToString("N0"), detail);
            Assert.Contains(201326593.ToString("N0"), detail);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task Discover_ShouldRejectInvalidWorkbookAndNonXlsxSession()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var invalid = await UploadAsync(ownerId, Encoding.UTF8.GetBytes("not a ZIP package"));

            using var request = CreateRequest(
                HttpMethod.Get,
                $"/datasets/import-sessions/{invalid.Id}/xlsx/worksheets",
                ownerId
            );
            using var response = await _fixture.Client.SendAsync(request, CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("InvalidWorkbook", problem.GetProperty("code").GetString());

            var csv = await UploadAsync(ownerId, Encoding.UTF8.GetBytes("Id,Name\n1,Alice"), "csv");

            using var wrongFormat = CreateRequest(
                HttpMethod.Get,
                $"/datasets/import-sessions/{csv.Id}/xlsx/worksheets",
                ownerId
            );
            using var wrongFormatResponse = await _fixture.Client.SendAsync(wrongFormat, CancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, wrongFormatResponse.StatusCode);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task GetSession_ShouldSerializeConcreteXlsxConfigurationAndPlan()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var session = await UploadAsync(ownerId, CreateWorkbook(("Sales", null, "<sheetData/>")));

            await using (var scope = _fixture.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var stored = await context.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
                var configuration = new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 2, 1, 1), true);

                stored.SetPreview(
                    new XlsxImportPlan(configuration, [new ImportColumnDefinition("Amount", "BIGINT")]),
                    DateTime.UtcNow
                );

                await context.SaveChangesAsync(CancellationToken);
            }

            using var request = CreateRequest(HttpMethod.Get, $"/datasets/import-sessions/{session.Id}", ownerId);
            using var response = await _fixture.Client.SendAsync(request, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("XLSX", body.GetProperty("sourceFormat").GetString());
            Assert.Equal("Sales", body.GetProperty("configuration").GetProperty("sheetName").GetString());
            Assert.Equal(1, body.GetProperty("plan").GetProperty("configuration")
                .GetProperty("range").GetProperty("startRow").GetInt32());
            Assert.Equal("Amount", body.GetProperty("plan").GetProperty("columns")[0].GetProperty("name").GetString());
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldPersistPlanPreserveSparseRowsAndExposeCellIssues()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var session = await UploadAsync(ownerId, CreateWorkbook(("Sales", null, """
                <sheetData>
                    <row r="4">
                        <c r="B4" t="inlineStr"><is><t>Name</t></is></c>
                        <c r="C4" t="inlineStr"><is><t>Amount</t></is></c>
                        <c r="D4" t="inlineStr"><is><t>Date</t></is></c>
                        <c r="E4" t="inlineStr"><is><t>Formula</t></is></c>
                        <c r="F4" t="inlineStr"><is><t>Empty</t></is></c>
                        <c r="G4" t="inlineStr"><is><t>Error</t></is></c>
                        <c r="H4" t="inlineStr"><is><t>Text</t></is></c>
                        <c r="I4" t="inlineStr"><is><t>Precise</t></is></c>
                    </row>
                    <row r="5">
                        <c r="B5" t="inlineStr"><is><t>Alice</t></is></c>
                        <c r="C5"><v>12</v></c>
                        <c r="D5" t="d"><v>2024-01-02</v></c>
                        <c r="E5"><f>1+1</f><v>2</v></c>
                        <c r="F5" t="inlineStr"><is><t></t></is></c>
                        <c r="G5" t="e"><v>#N/A</v></c>
                        <c r="H5" t="inlineStr"><is><t>bad_xD800_name</t></is></c>
                        <c r="I5"><v>9007199254740993</v></c>
                    </row>
                    <row r="7">
                        <c r="C7" t="inlineStr"><is><t>unknown</t></is></c>
                        <c r="E7"><f>1+2</f></c>
                        <c r="F7"/>
                        <c r="H7" t="inlineStr"><is><t>bad_x0000_name</t></is></c>
                        <c r="I7"><v>0.5</v></c>
                    </row>
                </sheetData>
                """)));

            var url = $"/datasets/import-sessions/{session.Id}/xlsx/preview";
            var configuration = new XlsxPreviewConfigurationRequest(
                "Sales",
                new XlsxCellRangeRequest(4, 7, 2, 9),
                true
            );

            using var response = await PreviewAsync(ownerId, url,
                new XlsxImportSessionPreviewRequest(session.Revision, configuration));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);

            var preview = await response.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal(session.Revision + 1, preview.Revision);
            Assert.True(preview.SuggestedHasHeader == true);
            Assert.False(preview.HasMoreRows);
            Assert.False(preview.HasTruncatedValues);
            Assert.NotNull(preview.Header);
            Assert.Equal(4, preview.Header.Row);
            Assert.Equal(2, preview.Header.StartColumn);
            Assert.Equal(new[] { 5, 6, 7 }, preview.Rows.Select(row => row.Row));
            Assert.All(preview.Rows[1].Cells, cell => Assert.Null(cell));

            Assert.Equal("Mixed", preview.Columns[1].Kind);
            Assert.Equal("VARCHAR", preview.Columns[1].SuggestedType);
            Assert.Equal("DATE", preview.Columns[2].SuggestedType);
            Assert.Equal("BIGINT", preview.Columns[3].SuggestedType);
            Assert.Equal(1, preview.Columns[3].IssueCellCount);
            Assert.Equal(1, preview.Columns[5].IssueCellCount);
            Assert.Equal(2, preview.Columns[6].IssueCellCount);
            Assert.True(preview.Columns[7].NumericPrecisionRisk);
            Assert.Equal("DECIMAL(17,1)", preview.Columns[7].SuggestedType);

            var first = preview.Rows[0].Cells;
            Assert.Equal("Alice", first[0]!.RawValue);
            Assert.Equal("2024-01-02", first[2]!.CandidateValue);
            Assert.True(first[3]!.HasFormula);
            Assert.False(first[3]!.HasIssue);
            Assert.Equal("2", first[3]!.RawValue);
            Assert.Equal(string.Empty, first[4]!.RawValue);
            Assert.True(first[5]!.HasIssue);
            Assert.Equal("#N/A", first[5]!.RawValue);
            Assert.True(first[6]!.HasEscapedInvalidUnicode);
            Assert.True(first[6]!.HasInvalidText);
            Assert.Equal("bad\\uD800name", first[6]!.RawValue);
            Assert.Equal("9007199254740993", first[7]!.RawValue);

            var last = preview.Rows[2].Cells;
            Assert.Null(last[0]);
            Assert.True(last[3]!.HasFormula);
            Assert.Equal("MissingFormulaResult", last[3]!.SourceKind);
            Assert.True(last[3]!.HasIssue);
            Assert.Equal("Blank", last[4]!.SourceKind);
            Assert.Null(last[4]!.RawValue);
            Assert.True(last[6]!.HasInvalidText);
            Assert.Equal("bad\0name", last[6]!.RawValue);

            using var renamedResponse = await PreviewAsync(ownerId, url,
                new XlsxImportSessionPreviewRequest(
                    preview.Revision,
                    configuration,
                    ["Customer", null, null, null, null, null, null, "Exact number"]
                ));
            Assert.Equal(HttpStatusCode.OK, renamedResponse.StatusCode);
            var renamed = await renamedResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(renamed);
            Assert.Equal(preview.Revision + 1, renamed.Revision);
            Assert.Equal("Customer", renamed.Columns[0].Name);
            Assert.True(renamed.Columns[0].NameWasOverridden);
            Assert.Equal("Amount", renamed.Columns[1].Name);
            Assert.False(renamed.Columns[1].NameWasOverridden);
            Assert.Equal("Name", renamed.Header!.Cells[0]!.RawValue);
            Assert.Equal("Exact number", renamed.Columns[7].Name);

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await context.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
            var plan = Assert.IsType<XlsxImportPlan>(stored.Plan);
            Assert.Equal(renamed.Configuration, plan.Configuration);
            Assert.Equal(renamed.Configuration, Assert.IsType<XlsxImportConfiguration>(stored.Configuration));
            Assert.Equal(renamed.Revision, stored.Revision);
            Assert.Equal(renamed.Columns.Select(column => new ImportColumnDefinition(column.Name, column.SuggestedType)), plan.Columns);
            Assert.Null(plan.ValidatedRowCount);
            Assert.Null(plan.ValidatedSourceSha256);
            Assert.Equal(ImportSessionStatus.Ready, stored.Status);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldAllowSmallerRangeAfterResourceLimit()
    {
        var owner = Guid.NewGuid();
        try
        {
            var session = await UploadAsync(owner, CreateWorkbook(("Sales", null, """
                <sheetData><row r="2"><c r="A2"><v>1</v></c></row></sheetData>
                """)));
            var url = $"/datasets/import-sessions/{session.Id}/xlsx/preview";
            var configuration = new XlsxPreviewConfigurationRequest(
                "Sales", new XlsxCellRangeRequest(1, 160001, 1, 200), false);
            var request = new XlsxImportSessionPreviewRequest(session.Revision, configuration);

            using var rejected = await PreviewAsync(owner, url, request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("ResourceLimitExceeded", problem.GetProperty("code").GetString());
            var detail = problem.GetProperty("detail").GetString();
            Assert.Contains("Sales", detail);
            Assert.Contains(32000000.ToString("N0"), detail);
            Assert.Contains(32000200.ToString("N0"), detail);

            using var smaller = await PreviewAsync(owner, url, request with
            {
                Configuration = configuration with { HasHeader = true }
            });
            Assert.Equal(HttpStatusCode.OK, smaller.StatusCode);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task Validate_ShouldRejectExpandedTextAndAcceptCorrections()
    {
        var owner = Guid.NewGuid();
        try
        {
            var rows = string.Concat(Enumerable.Range(1, 8193).Select(i =>
                $"<row r=\"{i}\"><c r=\"A{i}\" t=\"s\"><v>0</v></c></row>"));
            using var buffer = new MemoryStream();
            buffer.Write(CreateWorkbook(("Sales", null, $"<sheetData>{rows}</sheetData>")));
            buffer.Position = 0;
            using (var document = SpreadsheetDocument.Open(buffer, true))
            {
                var part = document.WorkbookPart!.AddNewPart<SharedStringTablePart>();
                part.SharedStringTable = new SharedStringTable(new SharedStringItem(new Text(new string('a', 32767))));
                part.SharedStringTable.Save();
            }

            var session = await UploadAsync(owner, buffer.ToArray());
            var url = $"/datasets/import-sessions/{session.Id}/xlsx";
            using var response = await PreviewAsync(owner, url + "/preview",
                new XlsxImportSessionPreviewRequest(session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 8193, 1, 1), false)));
            response.EnsureSuccessStatusCode();
            var preview = await response.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            using var rejected = await ValidateAsync(owner, url + "/validate",
                new XlsxImportSessionValidationRequest(preview.Revision, ["VARCHAR"]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("ResourceLimitExceeded", problem.GetProperty("code").GetString());
            Assert.Contains("UTF-8", problem.GetProperty("detail").GetString());

            using var corrected = await ValidateAsync(owner, url + "/validate",
                new XlsxImportSessionValidationRequest(preview.Revision, ["VARCHAR"], [new(8193, 1, "é")]));
            Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task Preview_ShouldRejectInvalidRequestsWithoutChangingSession()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var session = await UploadAsync(ownerId, CreateWorkbook(("Sales", null, """
                <sheetData>
                    <row r="1">
                        <c r="A1" t="inlineStr"><is><t>First</t></is></c>
                        <c r="B1" t="inlineStr"><is><t>Second</t></is></c>
                    </row>
                    <row r="2"><c r="A2"><v>1</v></c><c r="B2"><v>2</v></c></row>
                </sheetData>
                """)));
            var url = $"/datasets/import-sessions/{session.Id}/xlsx/preview";
            var configuration = new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 2, 1, 2), true);
            var body = new XlsxImportSessionPreviewRequest(session.Revision, configuration);

            using var foreign = await PreviewAsync(Guid.NewGuid(), url, body);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            using var noMutation = CreateRequest(HttpMethod.Post, url, ownerId);
            noMutation.Headers.Remove("X-Aperture-Request");
            noMutation.Content = JsonContent.Create(body);
            using var noMutationResponse = await _fixture.Client.SendAsync(noMutation, CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, noMutationResponse.StatusCode);

            foreach (var invalid in new[]
            {
                body with { ExpectedRevision = null },
                body with { Configuration = null },
                body with { Configuration = configuration with { HasHeader = null } },
                body with { Configuration = configuration with { Range = new XlsxCellRangeRequest(0, 2, 1, 2) } },
                body with { Configuration = configuration with { Range = new XlsxCellRangeRequest(1, 2, 1, 513) } },
                body with { ColumnNames = ["Only one"] },
                body with { ColumnNames = ["", null] },
                body with { ColumnNames = ["second", null] },
                body with { ColumnNames = [new string('x', 256), null] }
            })
            {
                using var invalidResponse = await PreviewAsync(ownerId, url, invalid);
                Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
            }

            using var missingSheet = await PreviewAsync(ownerId, url,
                body with { Configuration = configuration with { SheetName = "Missing" } });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, missingSheet.StatusCode);
            var problem = await missingSheet.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("WorksheetNotFound", problem.GetProperty("code").GetString());

            using var stale = await PreviewAsync(ownerId, url, body with { ExpectedRevision = session.Revision - 1 });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            var csv = await UploadAsync(ownerId, Encoding.UTF8.GetBytes("Id,Name\n1,Alice"), "csv");
            using var wrongFormat = await PreviewAsync(ownerId, $"/datasets/import-sessions/{csv.Id}/xlsx/preview",
                body with { ExpectedRevision = csv.Revision });
            Assert.Equal(HttpStatusCode.Conflict, wrongFormat.StatusCode);

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await context.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
            Assert.Equal(session.Revision, stored.Revision);
            Assert.Null(stored.Configuration);
            Assert.Null(stored.Plan);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldApplyRowAndTextLimitsWithoutReplacingSourceValues()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var longHeader = new string('h', 256);
            var duplicateHeader = new string('n', 255);
            var longValue = new string('a', 511) + "😀end";
            var text = new StringBuilder($"""
                <sheetData><row r="1">
                    <c r="A1" t="inlineStr"><is><t>{longHeader}</t></is></c>
                    <c r="B1" t="inlineStr"><is><t>{duplicateHeader}</t></is></c>
                    <c r="C1" t="inlineStr"><is><t>{duplicateHeader}</t></is></c>
                </row>
                """);

            for (var row = 2; row <= 102; row++)
            {
                text.Append($"""
                    <row r="{row}">
                        <c r="A{row}" t="inlineStr"><is><t>{longValue}</t></is></c>
                        <c r="B{row}"><v>{row}</v></c>
                    </row>
                    """);
            }

            text.Append("</sheetData>");
            var session = await UploadAsync(ownerId, CreateWorkbook(("Sales", null, text.ToString())));
            var url = $"/datasets/import-sessions/{session.Id}/xlsx/preview";
            var configuration = new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 102, 1, 3), true);

            using var response = await PreviewAsync(ownerId, url,
                new XlsxImportSessionPreviewRequest(session.Revision, configuration));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            Assert.Equal(100, preview.Rows.Count);
            Assert.Equal(101, preview.Rows[^1].Row);
            Assert.True(preview.HasMoreRows);
            Assert.True(preview.HasTruncatedValues);
            Assert.Equal("Column1", preview.Columns[0].Name);
            Assert.True(preview.Columns[0].HeaderNameChanged);
            Assert.Equal(longHeader, preview.Header!.Cells[0]!.RawValue);
            Assert.Equal(duplicateHeader, preview.Columns[1].Name);
            Assert.Equal(new string('n', 253) + "_2", preview.Columns[2].Name);
            Assert.True(preview.Columns[2].HeaderNameChanged);
            Assert.Equal("BIGINT", preview.Columns[1].SuggestedType);
            Assert.Equal(new string('a', 511), preview.Rows[0].Cells[0]!.RawValue);
            Assert.True(preview.Rows[0].Cells[0]!.IsTruncated);

            using var noHeader = await PreviewAsync(ownerId, url,
                new XlsxImportSessionPreviewRequest(preview.Revision, configuration with { HasHeader = false }));
            Assert.Equal(HttpStatusCode.OK, noHeader.StatusCode);
            var revised = await noHeader.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(revised);
            Assert.Equal(preview.Revision + 1, revised.Revision);
            Assert.Null(revised.Header);
            Assert.Equal(1, revised.Rows[0].Row);
            Assert.Equal(longHeader, revised.Rows[0].Cells[0]!.RawValue);
            Assert.Equal("Mixed", revised.Columns[1].Kind);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Preview_ShouldAllowOnlyOneUpdateForTheSameRevision()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var session = await UploadAsync(ownerId, CreateWorkbook(("Sales", null, """
                <sheetData><row r="1"><c r="A1"><v>1</v></c></row></sheetData>
                """)));
            var url = $"/datasets/import-sessions/{session.Id}/xlsx/preview";
            var body = new XlsxImportSessionPreviewRequest(
                session.Revision,
                new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 1, 1, 1), false)
            );

            var responses = await Task.WhenAll(PreviewAsync(ownerId, url, body), PreviewAsync(ownerId, url, body));

            try
            {
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            await using var scope = _fixture.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await context.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
            Assert.Equal(session.Revision + 1, stored.Revision);
            Assert.IsType<XlsxImportPlan>(stored.Plan);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Validate_ShouldScanBeyondPreviewAndPersistOnlySuccessfulPlan()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var text = new StringBuilder("""
                <sheetData>
                    <row r="1"><c r="B1" t="inlineStr"><is><t>Amount</t></is></c></row>
                """);

            for (var row = 2; row <= 101; row++)
            {
                text.Append($"""<row r="{row}"><c r="B{row}"><v>{row}</v></c></row>""");
            }

            text.Append("""
                <row r="102"><c r="B102" t="inlineStr"><is><t>unknown</t></is></c></row>
                <row r="103"><c r="B103"><v>12.5</v></c></row>
                </sheetData>
                """);

            var bytes = CreateWorkbook(("Sales", null, text.ToString()));
            var session = await UploadAsync(ownerId, bytes);
            var baseUrl = $"/datasets/import-sessions/{session.Id}";
            var validationUrl = baseUrl + "/xlsx/validate";

            using var noPreview = await ValidateAsync(ownerId, validationUrl,
                new XlsxImportSessionValidationRequest(session.Revision));
            Assert.Equal(HttpStatusCode.Conflict, noPreview.StatusCode);

            using var previewResponse = await PreviewAsync(ownerId, baseUrl + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(
                    session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 105, 2, 2), true)
                ));
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            var preview = await previewResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            Assert.Equal("BIGINT", Assert.Single(preview.Columns).SuggestedType);

            var request = new XlsxImportSessionValidationRequest(preview.Revision);

            using var foreign = await ValidateAsync(Guid.NewGuid(), validationUrl, request);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using var stale = await ValidateAsync(ownerId, validationUrl, request with { ExpectedRevision = session.Revision });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var invalidTypes = await ValidateAsync(ownerId, validationUrl, request with { ColumnTypes = ["NOT_A_TYPE"] });
            Assert.Equal(HttpStatusCode.BadRequest, invalidTypes.StatusCode);
            using var wrongCount = await ValidateAsync(ownerId, validationUrl, request with { ColumnTypes = ["BIGINT", "VARCHAR"] });
            Assert.Equal(HttpStatusCode.BadRequest, wrongCount.StatusCode);

            foreach (var type in new[] { "HUGEINT", "UHUGEINT" })
            {
                using var unsupported = await ValidateAsync(ownerId, validationUrl, request with { ColumnTypes = [type] });
                Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
            }

            using var failed = await ValidateAsync(ownerId, validationUrl, request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
            var failure = await failed.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("xlsx_cell_validation_failed", failure.GetProperty("code").GetString());
            Assert.Equal(preview.Revision, failure.GetProperty("revision").GetInt64());

            var diagnostics = failure.GetProperty("diagnostics").Deserialize<XlsxValidationDiagnostics>(JsonOptions);
            Assert.NotNull(diagnostics);
            Assert.Equal(104, diagnostics.RowCount);
            Assert.Equal(2L, diagnostics.IssueCount);
            Assert.False(diagnostics.HasMoreIssues);
            Assert.Equal(new[] { 102, 103 }, diagnostics.Issues.Select(issue => issue.Row));
            Assert.DoesNotContain(
                diagnostics.Issues,
                issue => issue.Column != 2 || issue.ColumnName != "Amount" || issue.TargetType != "BIGINT"
            );
            Assert.Equal("unknown", diagnostics.Issues[0].Cell.RawValue);
            Assert.Equal(XlsxValidationIssueKind.TypeMismatch, diagnostics.Issues[0].Kind);
            Assert.Equal("12.5", diagnostics.Issues[1].Cell.RawValue);
            Assert.Equal(XlsxValidationIssueKind.NumericPrecisionLoss, diagnostics.Issues[1].Kind);
            Assert.Equal(2L, Assert.Single(diagnostics.Columns).IssueCount);

            await using (var scope = _fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var stored = await db.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
                Assert.Equal(preview.Revision, stored.Revision);
                Assert.Null(Assert.IsType<XlsxImportPlan>(stored.Plan).ValidatedRowCount);
            }

            using var unvalidated = await ConfirmAsync(ownerId, baseUrl + "/confirm",
                new ConfirmImportSessionRequest(preview.Revision, "Sales"));
            Assert.Equal(HttpStatusCode.Conflict, unvalidated.StatusCode);

            using var success = await ValidateAsync(ownerId, validationUrl, request with { ColumnTypes = ["VARCHAR"] });
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
            Assert.True(success.Headers.CacheControl?.NoStore == true);
            var validated = await success.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            Assert.Equal(preview.Revision + 1, validated.Revision);
            Assert.Equal(104, validated.Plan.ValidatedRowCount);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), validated.Plan.ValidatedSourceSha256);
            Assert.Equal("VARCHAR", Assert.Single(validated.Plan.Columns).Type);
            Assert.Equal(0L, validated.Diagnostics.IssueCount);

            // An unsuccessful change of types must not replace the previously
            // validated plan or advance its revision.
            using var rejectedChange = await ValidateAsync(ownerId, validationUrl,
                new XlsxImportSessionValidationRequest(validated.Revision, ["BIGINT"]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedChange.StatusCode);

            await using var verify = _fixture.Services.CreateAsyncScope();
            var context = verify.ServiceProvider.GetRequiredService<AppDbContext>();
            var storedPlan = await context.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
            var plan = Assert.IsType<XlsxImportPlan>(storedPlan.Plan);
            Assert.Equal(validated.Plan.ValidatedSourceSha256, plan.ValidatedSourceSha256);
            Assert.Equal(validated.Revision, storedPlan.Revision);

            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE import_sessions
                SET "Plan" = jsonb_set("Plan", ARRAY['Columns','0','Type'], '"HUGEINT"')
                WHERE "Id" = {session.Id}
                """, CancellationToken);

            using var retired = await ConfirmAsync(ownerId, baseUrl + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Retired type"));
            Assert.Equal(HttpStatusCode.Conflict, retired.StatusCode);
            Assert.False(await context.ImportJobs.AnyAsync(job =>
                job.DatasetVersionId == storedPlan.DatasetVersionId, CancellationToken));
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Validate_ShouldCountAllIssuesAndRetainRawTemporalText()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var content = new StringBuilder("""
                <sheetData>
                    <row r="3">
                        <c r="D3" t="d"><v>2024-01-02T10:20:30+01:00</v></c>
                        <c r="E3" t="e"><v>#N/A</v></c>
                        <c r="F3"><f>1+2</f></c>
                        <c r="G3" t="inlineStr"><is><t>bad_x0000_text</t></is></c>
                    </row>
                """);

            for (var row = 4; row <= 106; row++)
            {
                content.Append($"""<row r="{row}"><c r="E{row}" t="e"><v>#DIV/0!</v></c></row>""");
            }

            content.Append("</sheetData>");
            var session = await UploadAsync(ownerId, CreateWorkbook(("Sales", null, content.ToString())));
            var baseUrl = $"/datasets/import-sessions/{session.Id}";

            using var previewResponse = await PreviewAsync(ownerId, baseUrl + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(
                    session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(3, 106, 4, 7), false)
                ));
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            var preview = await previewResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            using var response = await ValidateAsync(ownerId, baseUrl + "/xlsx/validate",
                new XlsxImportSessionValidationRequest(preview.Revision, ["VARCHAR", "VARCHAR", "VARCHAR", "VARCHAR"]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var failure = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            var diagnostics = failure.GetProperty("diagnostics").Deserialize<XlsxValidationDiagnostics>(JsonOptions);
            Assert.NotNull(diagnostics);

            Assert.Equal(104, diagnostics.RowCount);
            Assert.Equal(106L, diagnostics.IssueCount);
            Assert.True(diagnostics.HasMoreIssues);
            Assert.Equal(100, diagnostics.Issues.Count);
            Assert.Equal(1L, diagnostics.Columns[0].RawFormattedTextCount);
            Assert.Equal(104L, diagnostics.Columns[1].IssueCount);
            Assert.Equal(1L, diagnostics.Columns[2].IssueCount);
            Assert.Equal(1L, diagnostics.Columns[3].IssueCount);
            Assert.Equal(XlsxValidationIssueKind.ExcelError, diagnostics.Issues[0].Kind);
            Assert.Equal(XlsxValidationIssueKind.MissingFormulaResult, diagnostics.Issues[1].Kind);
            Assert.Equal(XlsxValidationIssueKind.InvalidText, diagnostics.Issues[2].Kind);
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task Validate_ShouldApplyManualCorrectionsToPhysicalAndMissingCells()
    {
        var ownerId = Guid.NewGuid();

        try
        {
            var bytes = CreateWorkbook(("Sales", null, """
                <sheetData>
                    <row r="4">
                        <c r="B4" t="inlineStr"><is><t>Amount</t></is></c>
                        <c r="C4" t="inlineStr"><is><t>Note</t></is></c>
                        <c r="D4" t="inlineStr"><is><t>Date</t></is></c>
                    </row>
                    <row r="5">
                        <c r="B5"><v>12.5</v></c>
                        <c r="C5" t="e"><v>#N/A</v></c>
                        <c r="D5" t="d"><v>2024-01-02T10:20:30+01:00</v></c>
                    </row>
                    <row r="7">
                        <c r="B7"><v>3</v></c>
                        <c r="C7" t="inlineStr"><is><t>bad_x0000_text</t></is></c>
                        <c r="D7"><f>1+2</f></c>
                    </row>
                </sheetData>
                """));
            var session = await UploadAsync(ownerId, bytes);
            var baseUrl = $"/datasets/import-sessions/{session.Id}";
            var validationUrl = baseUrl + "/xlsx/validate";

            using var previewResponse = await PreviewAsync(ownerId, baseUrl + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(
                    session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(4, 8, 2, 4), true)
                ));
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            var preview = await previewResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            var request = new XlsxImportSessionValidationRequest(preview.Revision, ["BIGINT", "VARCHAR", "DATE"]);

            using var initial = await ValidateAsync(ownerId, validationUrl, request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, initial.StatusCode);

            using var duplicate = await ValidateAsync(ownerId, validationUrl, request with
            {
                ManualCorrections = [new(5, 2, "12"), new(5, 2, "13")]
            });
            Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

            using var header = await ValidateAsync(ownerId, validationUrl, request with
            {
                ManualCorrections = [new(4, 2, "changed")]
            });
            Assert.Equal(HttpStatusCode.BadRequest, header.StatusCode);

            using var missingReplacement = CreateRequest(HttpMethod.Post, validationUrl, ownerId);
            missingReplacement.Content = JsonContent.Create(new
            {
                ExpectedRevision = preview.Revision,
                ManualCorrections = new[] { new { Row = 5, Column = 2 } }
            });
            using var missingResponse = await _fixture.Client.SendAsync(missingReplacement, CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, missingResponse.StatusCode);

            XlsxManualCorrectionRequest[] corrections =
            [
                new(8, 3, "=1+2"),
                new(7, 4, null),
                new(5, 4, "2024-01-02"),
                new(5, 2, "12"),
                new(6, 2, "7"),
                new(5, 3, null),
                new(7, 3, "")
            ];

            var invalidCorrections = corrections.ToArray();
            invalidCorrections[3] = new XlsxManualCorrectionRequest(5, 2, "1.5");
            invalidCorrections[4] = new XlsxManualCorrectionRequest(6, 2, "bad");
            using var invalid = await ValidateAsync(ownerId, validationUrl, request with { ManualCorrections = invalidCorrections });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            var failure = await invalid.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            var diagnostics = failure.GetProperty("diagnostics").Deserialize<XlsxValidationDiagnostics>(JsonOptions);
            Assert.NotNull(diagnostics);
            Assert.Equal(2L, diagnostics.IssueCount);
            Assert.Equal(7, diagnostics.AppliedCorrectionCount);
            Assert.Equal(2, diagnostics.NullCorrectionCount);
            Assert.All(diagnostics.Issues, issue => Assert.True(issue.IsManualCorrection));
            Assert.Equal("1.5", diagnostics.Issues[0].Cell.RawValue);
            Assert.Equal("12.5", diagnostics.Issues[0].OriginalCell?.RawValue);
            Assert.Equal(6, diagnostics.Issues[1].Row);
            Assert.Null(diagnostics.Issues[1].OriginalCell);

            using var success = await ValidateAsync(ownerId, validationUrl, request with { ManualCorrections = corrections });
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
            var validated = await success.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            Assert.Equal(preview.Revision + 1, validated.Revision);
            Assert.Equal(4, validated.Plan.ValidatedRowCount);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), validated.Plan.ValidatedSourceSha256);
            Assert.Equal(0L, validated.Diagnostics.IssueCount);
            Assert.Equal(7, validated.Diagnostics.AppliedCorrectionCount);
            Assert.Equal(2, validated.Diagnostics.NullCorrectionCount);

            using var revalidate = await ValidateAsync(ownerId, validationUrl,
                new XlsxImportSessionValidationRequest(validated.Revision));
            Assert.Equal(HttpStatusCode.OK, revalidate.StatusCode);
            var retained = await revalidate.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(retained);
            Assert.Equal(validated.Plan.ManualCorrections.ToArray(), retained.Plan.ManualCorrections.ToArray());

            using var cleared = await ValidateAsync(ownerId, validationUrl,
                new XlsxImportSessionValidationRequest(retained.Revision, ManualCorrections: []));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, cleared.StatusCode);

            await using var verify = _fixture.Services.CreateAsyncScope();
            var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
            var plan = Assert.IsType<XlsxImportPlan>(stored.Plan);
            Assert.Equal(retained.Revision, stored.Revision);
            Assert.Equal(retained.Plan.ManualCorrections.ToArray(), plan.ManualCorrections.ToArray());

            var storage = verify.ServiceProvider.GetRequiredService<IFileStorage>();
            await using var source = await storage.OpenReadAsync(stored.SourceStorageKey, CancellationToken);
            Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(source, CancellationToken));

            // Exercise the same cell stream the XLSX writer will consume.
            var path = Path.GetTempFileName();

            try
            {
                await File.WriteAllBytesAsync(path, bytes, CancellationToken);
                var cells = XlsxPreparedCellReader.ReadCells(new XlsxWorkbookReader(), path, plan, CancellationToken)
                    .ToArray();

                Assert.Equal(new[] { (5, 2), (5, 3), (5, 4), (6, 2), (7, 2), (7, 3), (7, 4), (8, 3) },
                    cells.Select(cell => (cell.Cell.Row, cell.Cell.Column)).ToArray());
                Assert.Equal(new[] { "12", null, "2024-01-02", "7", "3", "", null, "=1+2" },
                    cells.Select(cell => cell.Cell.SourceValue.Value).ToArray());
                Assert.Equal(XlsxCellValueKind.Blank, cells[1].Cell.SourceValue.Kind);
                Assert.Equal(XlsxCellValueKind.Text, cells[5].Cell.SourceValue.Kind);
                Assert.False(cells[^1].Cell.HasFormula);
                Assert.False(cells[4].IsManualCorrection);
            }
            finally
            {
                File.Delete(path);
            }
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Confirm_ShouldPublishCorrectedParquetOrRejectChangedSource(bool changeSource, bool exceedLimit)
    {
        var ownerId = Guid.NewGuid();

        try
        {
            const string content = """
                <sheetData>
                    <row r="4">
                        <c r="B4" t="inlineStr"><is><t>Amount</t></is></c>
                        <c r="C4" t="inlineStr"><is><t>Note</t></is></c>
                        <c r="D4" t="inlineStr"><is><t>Date</t></is></c>
                    </row>
                    <row r="5">
                        <c r="B5"><v>12.5</v></c>
                        <c r="C5" t="e"><v>#N/A</v></c>
                        <c r="D5" t="d"><v>2024-01-02T10:20:30+01:00</v></c>
                    </row>
                    <row r="7">
                        <c r="B7"><v>3</v></c>
                        <c r="C7" t="inlineStr"><is><t>bad_x0000_text</t></is></c>
                        <c r="D7"><f>1+2</f></c>
                    </row>
                </sheetData>
                """;

            var bytes = CreateWorkbook(("Sales", null, content));
            var session = await UploadAsync(ownerId, bytes);
            var baseUrl = $"/datasets/import-sessions/{session.Id}";
            var confirmationUrl = baseUrl + "/confirm";

            using var previewResponse = await PreviewAsync(ownerId, baseUrl + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(
                    session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(4, 8, 2, 4), true)
                ));
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            var preview = await previewResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            XlsxManualCorrectionRequest[] corrections =
            [
                new(5, 2, "12"),
                new(5, 3, null),
                new(5, 4, "2024-01-02"),
                new(6, 2, "7"),
                new(7, 3, ""),
                new(7, 4, "2024-01-03"),
                new(8, 3, "=1+2")
            ];

            using var validationResponse = await ValidateAsync(ownerId, baseUrl + "/xlsx/validate",
                new XlsxImportSessionValidationRequest(preview.Revision, ["BIGINT", "VARCHAR", "DATE"], corrections));
            Assert.Equal(HttpStatusCode.OK, validationResponse.StatusCode);
            var validated = await validationResponse.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            Assert.Equal(4, validated.Plan.ValidatedRowCount);

            var confirmation = new ConfirmImportSessionRequest(validated.Revision, "Sales");

            using var foreign = await ConfirmAsync(Guid.NewGuid(), confirmationUrl, confirmation);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using var stale = await ConfirmAsync(ownerId, confirmationUrl,
                confirmation with { ExpectedRevision = preview.Revision });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var response = await ConfirmAsync(ownerId, confirmationUrl, confirmation);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(result);

            using var repeated = await ConfirmAsync(ownerId, confirmationUrl, confirmation);
            Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
            Assert.Equal(result, await repeated.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(JsonOptions, CancellationToken));

            string sourceStorageKey;
            await using (var scope = _fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var stored = await db.ImportSessions.SingleAsync(item => item.Id == session.Id, CancellationToken);
                Assert.Equal(result.DatasetId, stored.DatasetId);
                Assert.Equal(result.DatasetVersionId, stored.DatasetVersionId);
                Assert.Equal(result.ImportJobId, stored.ConfirmedImportJobId);
                Assert.Equal(ImportSessionStatus.Confirmed, stored.Status);
                sourceStorageKey = stored.SourceStorageKey;

                if (exceedLimit)
                {
                    var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
                    string path;
                    await using (var source = await storage.OpenReadAsync(sourceStorageKey, CancellationToken))
                    {
                        path = Assert.IsType<FileStream>(source).Name;
                    }

                    using var changed = File.OpenWrite(path);
                    changed.SetLength(ImportSessionLimits.MaxXlsxFileBytes + 1);
                }
                else if (changeSource)
                {
                    // The correction would hide this changed value, so only
                    // the validated digest can detect the replacement.
                    var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
                    await storage.DeleteAsync(sourceStorageKey, CancellationToken);
                    await using var changed = new MemoryStream(
                        CreateWorkbook(("Sales", null, content.Replace("12.5", "13.5", StringComparison.Ordinal)))
                    );
                    await storage.SaveAsync(sourceStorageKey, changed, CancellationToken);
                }
            }

            await using (var processingScope = _fixture.Services.CreateAsyncScope())
            {
                var processor = processingScope.ServiceProvider.GetRequiredService<ImportJobProcessor>();
                Assert.True(await processor.ProcessNextAsync(CancellationToken));
            }

            await using var verification = _fixture.Services.CreateAsyncScope();
            var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
            var fileStorage = verification.ServiceProvider.GetRequiredService<LocalFileStorage>();

            var job = await context.ImportJobs.SingleAsync(
                item => item.DatasetVersionId == result.DatasetVersionId, CancellationToken);
            Assert.Equal(result.ImportJobId, job.Id);
            Assert.Equal(ImportSourceFormat.Xlsx, job.SourceFormat);
            Assert.Equal(1L, job.AttemptNumber);
            Assert.Equal(sourceStorageKey, job.SourceStorageKey);

            var plan = Assert.IsType<XlsxImportPlan>(job.Plan);
            Assert.Equal(4, plan.ValidatedRowCount);
            Assert.Equal(validated.Plan.ValidatedSourceSha256, plan.ValidatedSourceSha256);
            Assert.Equal(validated.Plan.ManualCorrections.ToArray(), plan.ManualCorrections.ToArray());
            Assert.Equal(new[] { "BIGINT", "VARCHAR", "DATE" }, plan.Columns.Select(column => column.Type));
            Assert.Equal(new XlsxCellRange(4, 8, 2, 4), plan.Configuration.Range);

            var dataset = await context.Datasets.SingleAsync(item => item.Id == result.DatasetId, CancellationToken);
            var version = await context.DatasetVersions.SingleAsync(item => item.Id == result.DatasetVersionId, CancellationToken);
            Assert.Equal(ownerId, dataset.OwnerId);
            Assert.Equal("Sales", dataset.Name);
            Assert.Equal(ImportSourceFormat.Xlsx, version.SourceFormat);
            Assert.Equal("sales.xlsx", version.OriginalFileName);
            Assert.Equal(bytes.Length, version.SourceFileSizeBytes);

            if (changeSource || exceedLimit)
            {
                Assert.Equal(ImportJobStatus.Failed, job.Status);
                if (exceedLimit)
                {
                    Assert.Contains("XLSX source snapshot", job.ErrorMessage);
                    Assert.Contains((ImportSessionLimits.MaxXlsxFileBytes + 1).ToString("N0"), job.ErrorMessage);
                }
                else
                {
                    Assert.Equal("The XLSX source no longer matches the validated import plan.", job.ErrorMessage);
                }

                Assert.Equal(DatasetVersionStatus.Failed, version.Status);
                Assert.Null(version.StorageKey);
                Assert.Null(dataset.CurrentVersionId);
                return;
            }

            Assert.Equal(ImportJobStatus.Completed, job.Status);
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(version.Id, dataset.CurrentVersionId);
            Assert.Equal(4, version.RowCount);
            Assert.Equal(3, version.ColumnCount);
            Assert.Equal(3, version.QualityIssueCount);
            Assert.NotNull(version.StorageKey);

            using var listRequest = CreateRequest(HttpMethod.Get, "/datasets", ownerId);
            using var listResponse = await _fixture.Client.SendAsync(listRequest, CancellationToken);
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            var list = await listResponse.Content.ReadFromJsonAsync<GetDatasetsResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(list);
            var item = Assert.Single(list.Items);
            Assert.Equal(dataset.Id, item.Id);
            Assert.Equal(version.Id, item.CurrentVersion?.Id);
            Assert.Equal("XLSX", item.SourceFormat);

            await using (var original = await fileStorage.OpenReadAsync(sourceStorageKey, CancellationToken))
            {
                Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(original, CancellationToken));
            }

            await fileStorage.ExecuteWithReadLeaseAsync(
                version.StorageKey,
                async (path, ct) =>
                {
                    Assert.Equal(new FileInfo(path).Length, version.ParquetFileSizeBytes);
                    await using var connection = new DuckDBConnection("DataSource=:memory:");
                    await connection.OpenAsync(ct);

                    await using var command = connection.CreateCommand();
                    command.CommandText = """
                        SELECT "Amount", "Note", CAST("Date" AS VARCHAR)
                        FROM read_parquet($path);
                        """;
                    command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));

                    await using var reader = await command.ExecuteReaderAsync(ct);
                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(12L, reader.GetInt64(0));
                    Assert.True(reader.IsDBNull(1));
                    Assert.Equal("2024-01-02", reader.GetString(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(7L, reader.GetInt64(0));
                    Assert.True(reader.IsDBNull(1));
                    Assert.True(reader.IsDBNull(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal(3L, reader.GetInt64(0));
                    Assert.Equal("", reader.GetString(1));
                    Assert.Equal("2024-01-03", reader.GetString(2));

                    Assert.True(await reader.ReadAsync(ct));
                    Assert.True(reader.IsDBNull(0));
                    Assert.Equal("=1+2", reader.GetString(1));
                    Assert.True(reader.IsDBNull(2));
                    Assert.False(await reader.ReadAsync(ct));

                    return true;
                },
                CancellationToken
            );
        }
        finally
        {
            await CleanupSessionsAsync(ownerId);
        }
    }

    [Fact]
    public async Task DecimalImport_ShouldPreserveExcelNumbersAndExactTextInParquet()
    {
        var owner = Guid.NewGuid();
        const string large = "99999999999999999999999999999999999999";
        var content = $"""
            <sheetData>
                <row r="1">
                    <c r="A1" t="inlineStr"><is><t>Price</t></is></c>
                    <c r="B1" t="inlineStr"><is><t>Id</t></is></c>
                    <c r="C1" t="inlineStr"><is><t>Small</t></is></c>
                    <c r="D1" t="inlineStr"><is><t>Flag</t></is></c>
                </row>
                <row r="2">
                    <c r="A2"><v>123.4500</v></c>
                    <c r="B2" t="inlineStr"><is><t>{large}</t></is></c>
                    <c r="C2"><v>1e-38</v></c>
                    <c r="D2" t="inlineStr"><is><t xml:space="preserve"> YeS </t></is></c>
                </row>
                <row r="3">
                    <c r="A3"><v>0.10000000000000001</v></c>
                    <c r="B3"><v>-9007199254740993</v></c>
                    <c r="D3"><v>0</v></c>
                </row>
            </sheetData>
            """;

        try
        {
            var session = await UploadAsync(owner, CreateWorkbook(("Sales", null, content)));
            var url = $"/datasets/import-sessions/{session.Id}";
            using var previewResponse = await PreviewAsync(owner, url + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 3, 1, 4), true)));
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            var preview = await previewResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            using var invalid = await ValidateAsync(owner, url + "/xlsx/validate",
                new XlsxImportSessionValidationRequest(preview.Revision,
                    ["DECIMAL(10,1)", "DECIMAL(38,0)", "DECIMAL(38,38)", "BOOLEAN"]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

            using var validation = await ValidateAsync(owner, url + "/xlsx/validate",
                new XlsxImportSessionValidationRequest(preview.Revision,
                    ["DECIMAL(10,2)", "DECIMAL(38,0)", "DECIMAL(38,38)", "BOOLEAN"]));
            Assert.Equal(HttpStatusCode.OK, validation.StatusCode);
            var validated = await validation.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            using var confirmation = await ConfirmAsync(owner, url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Decimal values"));
            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);
            var result = await confirmation.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(result);

            await using var scope = _fixture.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));
            var version = await scope.ServiceProvider.GetRequiredService<AppDbContext>().DatasetVersions
                .AsNoTracking()
                .SingleAsync(v => v.Id == result.DatasetVersionId, CancellationToken);
            Assert.Equal(DatasetVersionStatus.Ready, version.Status);
            Assert.Equal(1, version.QualityIssueCount);
            await scope.ServiceProvider.GetRequiredService<LocalFileStorage>().ExecuteWithReadLeaseAsync(
                version.StorageKey!, async (path, ct) =>
                {
                    await using var connection = new DuckDBConnection("DataSource=:memory:");
                    await connection.OpenAsync(ct);
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT Price::VARCHAR, Id::VARCHAR, Small::VARCHAR, Flag FROM read_parquet($path)";
                    command.Parameters.Add(new DuckDBParameter("path", DuckDbPath.ForFile(path)));
                    await using var reader = await command.ExecuteReaderAsync(ct);
                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal("123.45", reader.GetString(0));
                    Assert.Equal(large, reader.GetString(1));
                    Assert.Equal(".00000000000000000000000000000000000001", reader.GetString(2));
                    Assert.True(reader.GetBoolean(3));
                    Assert.True(await reader.ReadAsync(ct));
                    Assert.Equal("0.10", reader.GetString(0));
                    Assert.Equal("-9007199254740993", reader.GetString(1));
                    Assert.True(reader.IsDBNull(2));
                    Assert.False(reader.GetBoolean(3));
                    Assert.False(await reader.ReadAsync(ct));
                    return true;
                }, CancellationToken);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Fact]
    public async Task TemporalImport_ShouldReportCellIssuesAndPreserveRepairedValues()
    {
        var owner = Guid.NewGuid();
        var content = """
            <sheetData>
                <row r="1">
                    <c r="A1" t="inlineStr"><is><t>Day</t></is></c>
                    <c r="B1" t="inlineStr"><is><t>Instant</t></is></c>
                    <c r="C1" t="inlineStr"><is><t>Nanos</t></is></c>
                </row>
                <row r="2">
                    <c r="A2" t="inlineStr"><is><t>01/02/2024</t></is></c>
                    <c r="B2" t="d"><v>2024-01-02T00:15:00.123456+05:30</v></c>
                    <c r="C2" t="d"><v>1969-12-31T23:59:59.999999999</v></c>
                </row>
                <row r="3">
                    <c r="A3" t="inlineStr"><is><t>31/02/2024</t></is></c>
                    <c r="B3" t="d"><v>2024-01-02T10:20:30</v></c>
                    <c r="C3" t="inlineStr"><is><t>1970-01-01T00:00:00.0000000001</t></is></c>
                </row>
            </sheetData>
            """;
        try
        {
            var session = await UploadAsync(owner, CreateWorkbook(("Sales", null, content)));
            var url = $"/datasets/import-sessions/{session.Id}";
            using var previewResponse = await PreviewAsync(owner, url + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 3, 1, 3), true)));
            previewResponse.EnsureSuccessStatusCode();
            var preview = await previewResponse.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);

            var request = new XlsxImportSessionValidationRequest(preview.Revision,
                ["DATE", "TIMESTAMPTZ", "TIMESTAMP_NS"], DateFormats: ["MM/dd/yyyy", null, null]);
            using var invalid = await ValidateAsync(owner, url + "/xlsx/validate", request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            var diagnostics = problem.GetProperty("diagnostics").Deserialize<XlsxValidationDiagnostics>(JsonOptions);
            Assert.NotNull(diagnostics);
            Assert.Equal(new[]
            {
                XlsxValidationIssueKind.InvalidDate,
                XlsxValidationIssueKind.MissingUtcOffset,
                XlsxValidationIssueKind.TemporalPrecisionLoss
            }, diagnostics.Issues.Select(issue => issue.Kind));

            using var repaired = await ValidateAsync(owner, url + "/xlsx/validate", request with
            {
                ManualCorrections = [new(3, 1, "02/29/2024"), new(3, 2, "2024-01-02T10:20:30Z"),
                    new(3, 3, "1970-01-01T00:00:00.000000001")]
            });
            repaired.EnsureSuccessStatusCode();
            var validated = await repaired.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            using var confirmation = await ConfirmAsync(owner, url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Temporal values"));
            Assert.Equal(HttpStatusCode.Accepted, confirmation.StatusCode);
            var result = await confirmation.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(result);
            await using var scope = _fixture.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));
            using var rowsRequest = CreateRequest(HttpMethod.Get, $"/datasets/{result.DatasetId}/rows", owner);
            using var rowsResponse = await _fixture.Client.SendAsync(rowsRequest, CancellationToken);
            rowsResponse.EnsureSuccessStatusCode();
            var rows = await rowsResponse.Content.ReadFromJsonAsync<DatasetRowsResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(rows);
            Assert.Equal("2024-01-02", rows.Items[0]["Day"]);
            Assert.Equal("2024-01-01T18:45:00.123456Z", rows.Items[0]["Instant"]);
            Assert.Equal("1969-12-31T23:59:59.999999999", rows.Items[0]["Nanos"]);
            Assert.Equal("2024-02-29", rows.Items[1]["Day"]);
            Assert.Equal("2024-01-02T10:20:30Z", rows.Items[1]["Instant"]);
            Assert.Equal("1970-01-01T00:00:00.000000001", rows.Items[1]["Nanos"]);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    private async Task<HttpResponseMessage> ConfirmAsync(
        Guid ownerId,
        string url,
        ConfirmImportSessionRequest body)
    {
        using var request = CreateRequest(HttpMethod.Post, url, ownerId);
        request.Content = JsonContent.Create(body, options: JsonOptions);
        return await _fixture.Client.SendAsync(request, CancellationToken);
    }

    [Fact]
    public async Task WorkspaceAnalysis_ShouldIndexSparseXlsxRowsBeyondThePreview()
    {
        var owner = Guid.NewGuid();
        try
        {
            var rows = string.Concat(Enumerable.Range(1, 150).Select(i =>
                $"<row r=\"{i}\"><c r=\"B{i}\" t=\"e\"><v>#N/A</v></c><c r=\"C{i}\" t=\"e\"><v>#N/A</v></c></row>"));
            var session = await UploadAsync(owner, CreateWorkbook(("Sales", null, $"<sheetData>{rows}</sheetData>")));
            var url = $"/datasets/import-sessions/{session.Id}";
            using var preview = await PreviewAsync(owner, url + "/xlsx/preview", new(session.Revision,
                new XlsxPreviewConfigurationRequest("Sales", new(1, 150, 2, 5), false)));
            preview.EnsureSuccessStatusCode();
            var id = Guid.NewGuid();
            var analysis = url + "/analyses/" + id;
            using var validation = await ValidateAsync(owner, url + "/xlsx/validate?analysisId=" + id,
                new(session.Revision + 1, ["VARCHAR", "VARCHAR", "VARCHAR", "VARCHAR"],
                    [new(150, 4, ""), new(150, 5, null)]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);
            var status = await GetAsync<System.Text.Json.Nodes.JsonObject>(owner, analysis);
            var group = status["groups"]!.AsArray().Single()!;
            Assert.Equal("value.ExcelError", (string?)group["code"]);
            Assert.Equal(300, (int)group["occurrences"]!);
            Assert.Equal(150, (int)group["records"]!);
            var tail = await GetAsync<ImportAnalysisPage>(owner, analysis + "/groups/value.ExcelError/records?start=148");
            Assert.Equal(new long[] { 149, 150 }, tail.Rows);
            Assert.Null(tail.NextStart);
            var row = await GetAsync<System.Text.Json.Nodes.JsonObject>(owner, analysis + "/records/150");
            Assert.Equal("Sales", (string?)row["sheet"]);
            var cells = row["cells"]!.AsArray();
            Assert.Equal("#N/A", (string?)cells[0]!["value"]);
            Assert.Equal("emptyText", (string?)cells[2]!["kind"]);
            Assert.Equal("null", (string?)cells[3]!["kind"]);
            Assert.Equal("missing", (string?)cells[3]!["sourceKind"]);
            var missing = await GetAsync<System.Text.Json.Nodes.JsonObject>(owner, analysis + "/records/149/cells/4");
            Assert.Equal("missing", (string?)missing["kind"]);
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    private async Task<HttpResponseMessage> ValidateAsync(
        Guid ownerId,
        string url,
        XlsxImportSessionValidationRequest body)
    {
        using var request = CreateRequest(HttpMethod.Post, url, ownerId);
        request.Content = JsonContent.Create(body, options: JsonOptions);
        return await _fixture.Client.SendAsync(request, CancellationToken);
    }

    private async Task<HttpResponseMessage> PreviewAsync(
        Guid ownerId,
        string url,
        XlsxImportSessionPreviewRequest body)
    {
        using var request = CreateRequest(HttpMethod.Post, url, ownerId);
        request.Content = JsonContent.Create(body, options: JsonOptions);
        return await _fixture.Client.SendAsync(request, CancellationToken);
    }

    private async Task<T> GetAsync<T>(Guid ownerId, string url) where T : class
    {
        using var request = CreateRequest(HttpMethod.Get, url, ownerId);
        using var response = await _fixture.Client.SendAsync(request, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);

        var result = await response.Content.ReadFromJsonAsync<T>(JsonOptions, CancellationToken);
        Assert.NotNull(result);
        return result;
    }

    [Fact]
    public async Task TemporalImport_ShouldInterpretOnlyTextUsingSelectedDateFormat()
    {
        var owner = Guid.NewGuid();
        var workbook = CreateWorkbook(("Sales", null, """
            <sheetData>
                <row r="1"><c r="A1" t="inlineStr"><is><t>Day</t></is></c></row>
                <row r="2"><c r="A2" t="d"><v>2024-01-02</v></c></row>
                <row r="3"><c r="A3" s="1"><v>43831</v></c></row>
                <row r="4"><c r="A4" t="inlineStr"><is><t>1/2/2024</t></is></c></row>
            </sheetData>
            """));
        using var buffer = new MemoryStream();
        buffer.Write(workbook);
        buffer.Position = 0;
        using (var document = SpreadsheetDocument.Open(buffer, true))
        {
            var styles = document.WorkbookPart!.AddNewPart<WorkbookStylesPart>();
            styles.Stylesheet = new Stylesheet(new CellFormats(
                new CellFormat { NumberFormatId = 0 }, new CellFormat { NumberFormatId = 14 }));
            styles.Stylesheet.Save();
        }

        try
        {
            var session = await UploadAsync(owner, buffer.ToArray());
            var url = $"/datasets/import-sessions/{session.Id}";
            using var response = await PreviewAsync(owner, url + "/xlsx/preview",
                new XlsxImportSessionPreviewRequest(session.Revision,
                    new XlsxPreviewConfigurationRequest("Sales", new XlsxCellRangeRequest(1, 4, 1, 1), true)));
            response.EnsureSuccessStatusCode();
            var preview = await response.Content.ReadFromJsonAsync<XlsxImportSessionPreviewResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(preview);
            using var validation = await ValidateAsync(owner, url + "/xlsx/validate",
                new XlsxImportSessionValidationRequest(preview.Revision, ["DATE"], DateFormats: ["dd/MM/yyyy"]));
            validation.EnsureSuccessStatusCode();
            var validated = await validation.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(validated);
            using var confirmation = await ConfirmAsync(owner, url + "/confirm",
                new ConfirmImportSessionRequest(validated.Revision, "Mixed dates"));
            confirmation.EnsureSuccessStatusCode();
            var result = await confirmation.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(result);
            await using var scope = _fixture.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(CancellationToken));
            using var rowsRequest = CreateRequest(HttpMethod.Get, $"/datasets/{result.DatasetId}/rows", owner);
            using var rowsResponse = await _fixture.Client.SendAsync(rowsRequest, CancellationToken);
            rowsResponse.EnsureSuccessStatusCode();
            var rows = await rowsResponse.Content.ReadFromJsonAsync<DatasetRowsResponse>(JsonOptions, CancellationToken);
            Assert.NotNull(rows);
            Assert.Equal(new[] { "2024-01-02", "2024-01-02", "2024-02-01" }, rows.Items.Select(row => row["Day"]));
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    private async Task<ImportSessionResponse> UploadAsync(Guid ownerId, byte[] bytes, string route = "xlsx")
    {
        using var request = CreateRequest(HttpMethod.Post, $"/datasets/import-sessions/{route}", ownerId);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent(bytes), "file", $"sales.{route}");
        request.Content = multipart;

        using var response = await _fixture.Client.SendAsync(request, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<ImportSessionResponse>(JsonOptions, CancellationToken);
        Assert.NotNull(session);
        Assert.Equal($"/datasets/import-sessions/{session.Id}", response.Headers.Location?.ToString());
        return session;
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, Guid ownerId)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        request.Headers.Add("X-Aperture-Request", "fetch");
        return request;
    }

    private async Task CleanupSessionsAsync(Guid ownerId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sessions = scope.ServiceProvider.GetRequiredService<IImportSessionLifecycleStore>();
        var ownedSessions = await context.ImportSessions
            .Where(session => session.OwnerId == ownerId)
            .Select(session => new { session.Id, session.DatasetId })
            .ToListAsync(CancellationToken);

        foreach (var session in ownedSessions)
        {
            var status = await sessions.CancelAsync(session.Id, ownerId, CancellationToken);
            if (status is CancelImportSessionResult.AlreadyConfirmed)
            {
                var datasets = scope.ServiceProvider.GetRequiredService<IDatasetDeletionStore>();
                await datasets.DeleteAsync(session.DatasetId, ownerId, CancellationToken);
            }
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

    private static byte[] CreateWorkbook(params (string Name, SheetStateValues? State, string Content)[] worksheets)
    {
        using var stream = new MemoryStream();

        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook(new WorkbookProperties { Date1904 = true });
            var sheets = workbookPart.Workbook.AppendChild(new Sheets());

            for (var index = 0; index < worksheets.Length; index++)
            {
                var worksheet = worksheets[index];
                var part = workbookPart.AddNewPart<WorksheetPart>();
                var xml = $"""
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                        {worksheet.Content}
                    </worksheet>
                    """;

                using var data = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                part.FeedData(data);

                var sheet = new Sheet
                {
                    Id = workbookPart.GetIdOfPart(part),
                    Name = worksheet.Name,
                    SheetId = (uint)(index + 1)
                };

                if (worksheet.State is { } state)
                {
                    sheet.State = state;
                }

                sheets.AppendChild(sheet);
            }

            workbookPart.Workbook.Save();
        }

        return stream.ToArray();
    }
}
