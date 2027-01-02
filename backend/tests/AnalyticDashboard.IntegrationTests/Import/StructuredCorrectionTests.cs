using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class StructuredCorrectionTests(ApiFixture fixture) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly Guid _owner = Guid.NewGuid();
    private string _url = "/datasets/import-sessions";
    private ImportSessionResponse? _session;
    private byte[]? _bytes;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_session is null)
            return;
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ImportAnalysisRegistry>().CancelSession(_owner, _session.Id);
        var session = await services.GetRequiredService<AppDbContext>().ImportSessions
            .AsNoTracking().SingleOrDefaultAsync(s => s.Id == _session.Id, Ct);
        if (session?.Status == ImportSessionStatus.Confirmed)
            await services.GetRequiredService<IDatasetDeletionStore>().DeleteAsync(session.DatasetId, _owner, Ct);
        else
            await services.GetRequiredService<IImportSessionLifecycleStore>().CancelAsync(_session.Id, _owner, Ct);

        var cleanup = services.GetRequiredService<StorageCleanupProcessor>();
        for (var i = 0; i < 20 && await cleanup.ProcessNextAsync(Ct); i++) { }
    }

    [Theory]
    [InlineData("csv", ',', '"', '"')]
    [InlineData("tsv", '\t', '\'', '\\')]
    public async Task StructuredEdit_ShouldPublishExactValuesAndPreserveSource(
        string format, char delimiter, char quote, char escape)
    {
        var text = $"A{delimiter}B{delimiter}C\r\nx{delimiter}keep{delimiter}y\r\n"
            + $"2{delimiter}z{delimiter}3{delimiter}extra{delimiter}last\r\n4{delimiter}short\r\n";
        var analysis = await PreviewAsync(format, text, delimiter, quote, escape);
        var target = $"Łódź{delimiter}{quote}{escape}🌐\r\nnext";
        using var rejected = await EditAsync(analysis, new(analysis.BaseRevision, analysis.SettingsKey!,
            Guid.NewGuid(), 3, Fields: ["2", target, "3"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);

        var repaired = await ApplyAsync(analysis, 3, fields: ["2", target, "3"], discard: true);
        var missing = await ApplyAsync(repaired, 4, fields: ["4", "", null]);
        var first = await ApplyAsync(missing, 2, new(1, "1"));
        Assert.Single(first.Groups);
        var final = await ApplyAsync(first, 2, new(3, null));
        Assert.Empty(final.Groups);
        Assert.Null(final.ValidatedRevision);
        using var stale = await EditAsync(first, new(first.BaseRevision, first.SettingsKey!,
            Guid.NewGuid(), 2, new(3, "12")));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.ValidatedImportArtifacts.AnyAsync(a => a.SessionId == _session!.Id, Ct));
        var stored = await db.ImportSessions.AsNoTracking().SingleAsync(s => s.Id == _session!.Id, Ct);
        var draft = Assert.IsType<DelimitedTextImportPlan>(stored.Plan);
        Assert.Null(draft.ValidatedRowCount);
        Assert.Equal(3, draft.ManualCorrections.Count);
        Assert.All(draft.ManualCorrections, c => Assert.Equal(64, c.OriginalRecordSha256!.Length));
        var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();
        await using (var source = await storage.OpenReadAsync(stored.SourceStorageKey, Ct))
        {
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer, Ct);
            Assert.Equal(_bytes, buffer.ToArray());
        }

        var rows = await PublishAsync(final, false);
        Assert.Equal(new[] { "1", "keep", null }, rows[0]);
        Assert.Equal(new[] { "2", target, "3" }, rows[1]);
        Assert.Equal(new[] { "4", "", null }, rows[2]);
    }

    [Theory]
    [InlineData("csv", ',')]
    [InlineData("tsv", '\t')]
    public async Task Undo_ShouldRestoreOneCellOutsideTheIndexAndKeepSiblingAndSkip(string format, char delimiter)
    {
        var input = $"A{delimiter}B{delimiter}C\n\"x\"{delimiter}keep{delimiter}bad\n2{delimiter}short\n"
            + $"3{delimiter}end{delimiter}4\n";
        var analysis = await PreviewAsync(format, input, delimiter, '"', '"');
        var first = await ApplyAsync(analysis, 2, new(1, "7"));
        var second = await ApplyAsync(first, 2, new(3, null));
        using var skip = await EditAsync(second, new(second.BaseRevision, second.SettingsKey!, Guid.NewGuid(), 3, Skip: true));
        skip.EnsureSuccessStatusCode();
        var clean = await ResultAsync(skip);
        Assert.Empty(clean.Groups);
        using var absent = await SendAsync(HttpMethod.Get, $"/analyses/{clean.AnalysisId}/records/2");
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var undo = new StructuredCorrection(clean.BaseRevision, clean.SettingsKey!, Guid.NewGuid(), 2,
            Undo: true, UndoColumn: 1);
        using var foreign = await EditAsync(clean, undo, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var badKey = await EditAsync(clean, undo with { SettingsKey = new string('0', 64) });
        Assert.Equal(HttpStatusCode.Conflict, badKey.StatusCode);
        using var whole = await EditAsync(clean, undo with { UndoColumn = null });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, whole.StatusCode);
        using var undone = await EditAsync(clean, undo);
        undone.EnsureSuccessStatusCode();
        var reopened = await ResultAsync(undone);
        var before = JsonSerializer.Deserialize<JsonElement>(await undone.Content.ReadAsStringAsync(Ct)).GetProperty("before");
        Assert.Equal("x", before[0].GetProperty("beforeRepairValue").GetString());
        Assert.Equal("bad", before[2].GetProperty("beforeRepairValue").GetString());
        Assert.True(before[2].GetProperty("isCorrection").GetBoolean());
        Assert.Single(reopened.Groups);
        using var stale = await EditAsync(clean, undo);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var row = await SendAsync(HttpMethod.Get, $"/analyses/{reopened.AnalysisId}/records/2");
        var details = await row.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("x", details.GetProperty("cells")[0].GetProperty("value").GetString());
        Assert.Equal("null", details.GetProperty("cells")[2].GetProperty("kind").GetString());
        Assert.Equal("bad", details.GetProperty("cells")[2].GetProperty("beforeRepairValue").GetString());
        var fixedAgain = await ApplyAsync(reopened, 2, new(1, "8"));
        var rows = await PublishAsync(fixedAgain, false);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "8", "keep", null }, rows[0]);
        Assert.Equal(new[] { "3", "end", "4" }, rows[1]);
    }

    [Fact]
    public async Task Undo_ShouldInvalidateTheValidatedRevisionAndKeepOriginalSourceVerification()
    {
        var analysis = await PreviewAsync("csv", "A,B,C\nwrong,keep,3\n", ',', '"', '"');
        var draft = await ApplyAsync(analysis, 2, new(1, "7"));
        var id = Guid.NewGuid();
        using var validation = await SendAsync(HttpMethod.Post, "/validate?analysisId=" + id,
            new { expectedRevision = draft.BaseRevision });
        validation.EnsureSuccessStatusCode();
        var approved = await StatusAsync(id);
        var revision = approved.ValidatedRevision!.Value;
        using var undone = await EditAsync(approved, new(revision, approved.SettingsKey!, Guid.NewGuid(), 2,
            Undo: true, UndoColumn: 1));
        undone.EnsureSuccessStatusCode();
        var reopened = await ResultAsync(undone);
        Assert.Equal(revision + 1, reopened.BaseRevision);
        Assert.Equal("value.TypeMismatch", Assert.Single(reopened.Groups).Code);
        using var oldConfirm = await SendAsync(HttpMethod.Post, "/confirm", new ConfirmImportSessionRequest(revision, "Data"));
        Assert.Equal(HttpStatusCode.Conflict, oldConfirm.StatusCode);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var artifact = await db.ValidatedImportArtifacts.SingleAsync(a => a.SessionId == _session!.Id, Ct);
        Assert.Equal(ValidatedImportArtifactState.Retired, artifact.State);
    }

    [Fact]
    public async Task Undo_ShouldRestoreSkippedAndReplacedRecordsWithoutRemovingOtherRepairs()
    {
        var initial = await PreviewAsync("csv", "A,B,C\n1,short\n2,extra,3,4\n3,keep,4\n", ',', '"', '"');
        var fixedRow = await ApplyAsync(initial, 2, fields: ["1", "short", "2"]);
        using var skippedResponse = await EditAsync(fixedRow, new(fixedRow.BaseRevision, fixedRow.SettingsKey!,
            Guid.NewGuid(), 3, Skip: true));
        skippedResponse.EnsureSuccessStatusCode();
        var skipped = await ResultAsync(skippedResponse);
        Assert.Empty(skipped.Groups);
        using var restore = await EditAsync(skipped, new(skipped.BaseRevision, skipped.SettingsKey!,
            Guid.NewGuid(), 3, Undo: true));
        restore.EnsureSuccessStatusCode();
        var reopened = await ResultAsync(restore);
        Assert.Equal("structure.ExtraFields", Assert.Single(reopened.Groups).Code);
        using var undoRow = await EditAsync(reopened, new(reopened.BaseRevision, reopened.SettingsKey!,
            Guid.NewGuid(), 2, Undo: true));
        undoRow.EnsureSuccessStatusCode();
        Assert.Equal(2, (await ResultAsync(undoRow)).Groups.Length);
    }

    [Fact]
    public async Task StructuredEdit_ShouldFenceOwnerRevisionAndUncertainBoundary()
    {
        var analysis = await PreviewAsync("csv", "A,B,C\nwrong,keep,3\n1,\"unfinished\n", ',', '"', '"');
        Assert.Equal("partial", analysis.State);
        var request = new StructuredCorrection(analysis.BaseRevision, analysis.SettingsKey!, Guid.NewGuid(), 2, new(1, "1"));
        using var foreign = await EditAsync(analysis, request, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var stale = await EditAsync(analysis, request with { ExpectedRevision = analysis.BaseRevision - 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var wrong = await EditAsync(analysis, request with { SettingsKey = new string('0', 64) });
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        using var uncertain = await EditAsync(analysis, request with { Row = 3 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, uncertain.StatusCode);
        using var skip = await EditAsync(analysis, request with { Cell = null, Skip = true });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, skip.StatusCode);
        using var invalidSkip = await EditAsync(analysis, request with { Cell = null, Skip = true, Row = 3 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidSkip.StatusCode);
        using var healthy = await EditAsync(analysis, request with { Cell = new(2, "changed") });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, healthy.StatusCode);
        using var cancel = await SendAsync(HttpMethod.Delete, "/analyses/" + analysis.AnalysisId);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        using var after = await EditAsync(analysis, request);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task Correction_ShouldReturnPriorRepairMetadataForTheWholeRow()
    {
        await UploadAsync("csv", "A,B,C\nwrong,keep\n"u8.ToArray());
        using var preview = await SendAsync(HttpMethod.Post, "/preview",
            new ImportSessionPreviewRequest(_session!.Revision,
                new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, true, '"', '"', false),
                ["A", "B", "C"]));
        preview.EnsureSuccessStatusCode();
        var id = Guid.NewGuid();
        using var validation = await SendAsync(HttpMethod.Post, "/validate?analysisId=" + id,
            new ImportSessionValidationRequest(_session.Revision + 1, ["BIGINT", "VARCHAR", "BIGINT"],
                new CsvRepairOptions(PadMissingTrailingFields: true)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);
        var analysis = await StatusAsync(id);
        using var result = await EditAsync(analysis, new(analysis.BaseRevision, analysis.SettingsKey!, Guid.NewGuid(),
            2, new(1, "7")));
        result.EnsureSuccessStatusCode();
        var before = (await result.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("before");
        Assert.Equal("missing", before[2].GetProperty("beforeRepairKind").GetString());
        Assert.Equal("null", before[2].GetProperty("kind").GetString());
        Assert.True(before[2].GetProperty("isCorrection").GetBoolean());
        Assert.Equal("keep", before[1].GetProperty("beforeRepairValue").GetString());
    }

    [Fact]
    public async Task StructuredEdit_ShouldKeepEarlierFragmentsAndQuotedFields()
    {
        const string input = "A,B,C\nwrong,\"a,\"\"b\"\"\nsecond\",3\n";
        await UploadAsync("csv", Encoding.UTF8.GetBytes(input));
        using var preview = await SendAsync(HttpMethod.Post, "/preview",
            new ImportSessionPreviewRequest(_session!.Revision,
                new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, true, '"', '"', false),
                ["A", "B", "C"]));
        preview.EnsureSuccessStatusCode();
        var id = Guid.NewGuid();
        using var validation = await SendAsync(HttpMethod.Post, "/validate?analysisId=" + id,
            new ImportSessionValidationRequest(_session.Revision + 1, ["BIGINT", "VARCHAR", "BIGINT"],
                FragmentCorrections: [new(input.IndexOf("second", StringComparison.Ordinal), "second", "edited")]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);
        var analysis = await StatusAsync(id);
        var draft = await ApplyAsync(analysis, 2, new(1, "7"));
        var rows = await PublishAsync(draft, false);
        Assert.Equal(new[] { "7", "a,\"b\"\nedited", "3" }, Assert.Single(rows));
    }

    [Fact]
    public async Task StructuredEdit_ShouldAllowOnlyOneConcurrentRevision()
    {
        var analysis = await PreviewAsync("csv", "A,B,C\nwrong,keep,3\n", ',', '"', '"');
        var request = new StructuredCorrection(analysis.BaseRevision, analysis.SettingsKey!, Guid.NewGuid(), 2, new(1, "1"));
        var responses = await Task.WhenAll(EditAsync(analysis, request),
            EditAsync(analysis, request with { NextAnalysisId = Guid.NewGuid(), Cell = new(1, "2") }));
        using var first = responses[0];
        using var second = responses[1];
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

        await using var scope = fixture.Services.CreateAsyncScope();
        var session = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ImportSessions
            .SingleAsync(s => s.Id == _session!.Id, Ct);
        Assert.Equal(analysis.BaseRevision + 1, session.Revision);
        Assert.Null(session.Plan!.ValidatedRowCount);
    }

    [Fact]
    public async Task StructuredEdit_CancelDuringSave_ShouldLeaveThePreviousRevisionIntact()
    {
        var analysis = await PreviewAsync("csv", "A,B,C\nwrong,keep,3\n", ',', '"', '"');
        var request = new StructuredCorrection(analysis.BaseRevision, analysis.SettingsKey!, Guid.NewGuid(), 2, new(1, "1"));
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await using (await services.GetRequiredService<IOwnerWriteTransactionFactory>().BeginAsync(_owner, Ct))
        {
            var pending = EditAsync(analysis, request);
            var registry = services.GetRequiredService<ImportAnalysisRegistry>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (registry.Read(_owner, _session!.Id, request.NextAnalysisId, analysis.BaseRevision,
                null, 0, 50, null, null, out _) is not ImportAnalysisStatus { State: "running" })
            {
                await Task.Delay(10, timeout.Token);
            }

            using var cancel = await SendAsync(HttpMethod.Delete, "/analyses/" + request.NextAnalysisId);
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
            using var cancelled = await pending.WaitAsync(timeout.Token);
            Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        }

        var session = await services.GetRequiredService<AppDbContext>().ImportSessions
            .SingleAsync(s => s.Id == _session!.Id, Ct);
        Assert.Equal(analysis.BaseRevision, session.Revision);
        Assert.Empty(Assert.IsType<DelimitedTextImportPlan>(session.Plan).ManualCorrections);
        Assert.Equal("complete", (await StatusAsync(analysis.AnalysisId)).State);
    }

    [Fact]
    public async Task StructuredEdit_ShouldRejectSourceChangesAfterCorrectionEvenWhenTheEditedRowIsUnchanged()
    {
        var analysis = await PreviewAsync("csv", "A,B,C\nwrong,keep,3\n4,other,5\n", ',', '"', '"');
        var draft = await ApplyAsync(analysis, 2, new(1, "1"));
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var source = await db.ImportSessions.Where(s => s.Id == _session!.Id).Select(s => s.SourceStorageKey).SingleAsync(Ct);
        var storage = services.GetRequiredService<LocalFileStorage>();
        await storage.DeleteAsync(source, Ct);
        await storage.SaveAsync(source, new MemoryStream("A,B,C\nwrong,keep,3\n4,other,6\n"u8.ToArray()), Ct);
        using var result = await SendAsync(HttpMethod.Post, "/validate", new { expectedRevision = draft.BaseRevision });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, result.StatusCode);
        Assert.False(await db.ValidatedImportArtifacts.AnyAsync(a => a.SessionId == _session!.Id, Ct));
        using var confirm = await SendAsync(HttpMethod.Post, "/confirm", new ConfirmImportSessionRequest(draft.BaseRevision, "Data"));
        Assert.Equal(HttpStatusCode.Conflict, confirm.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Correction_ShouldReportUnavailableSource(bool xlsx)
    {
        var analysis = xlsx ? await PreviewWorkbookAsync()
            : await PreviewAsync("csv", "A,B,C\nwrong,keep,3\n", ',', '"', '"');
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var session = await services.GetRequiredService<AppDbContext>().ImportSessions.SingleAsync(s => s.Id == _session!.Id, Ct);
        await services.GetRequiredService<LocalFileStorage>().DeleteAsync(session.SourceStorageKey, Ct);
        using var result = await EditAsync(analysis, new(analysis.BaseRevision, analysis.SettingsKey!, Guid.NewGuid(),
            xlsx ? 7 : 2, new(xlsx ? 2 : 1, "1")));
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Equal("SourceUnavailable", (await result.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task StructuredEdit_ShouldRejectUnrepresentableValuesAndMissingValueProperty()
    {
        var analysis = await PreviewAsync("csv", "A,B,C\n1,short\n", ',', null, null);
        foreach (var value in new[] { "", "a,b", "a\nb", "a\0b" })
        {
            using var response = await EditAsync(analysis, new(analysis.BaseRevision, analysis.SettingsKey!,
                Guid.NewGuid(), 2, Fields: ["1", value, "3"]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
        using var spoofed = await SendAsync(HttpMethod.Post, $"/analyses/{analysis.AnalysisId}/corrections",
            new { expectedRevision = analysis.BaseRevision, analysis.SettingsKey, nextAnalysisId = Guid.NewGuid(),
                row = 2, fields = new[] { "1", "safe", "3" }, offset = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, spoofed.StatusCode);
        using var omitted = await SendAsync(HttpMethod.Post, $"/analyses/{analysis.AnalysisId}/corrections",
            new { expectedRevision = analysis.BaseRevision, analysis.SettingsKey, nextAnalysisId = Guid.NewGuid(),
                row = 2, cell = new { column = 2 } });
        Assert.Equal(HttpStatusCode.BadRequest, omitted.StatusCode);
    }

    [Fact]
    public async Task StructuredEdit_ShouldKeepXlsxCoordinatesAndExistingCorrections()
    {
        var analysis = await PreviewWorkbookAsync();
        var first = await ApplyAsync(analysis, 7, new(2, null));
        using var details = await SendAsync(HttpMethod.Get, $"/analyses/{first.AnalysisId}/records/7/cells/2");
        var cell = await details.Content.ReadFromJsonAsync<DiagnosticCell>(Json, Ct);
        Assert.Equal("null", cell!.Kind);
        Assert.Equal("#N/A", cell.OriginalValue);
        var final = await ApplyAsync(first, 7, new(3, ""));
        Assert.Empty(final.Groups);
        using var undo = await EditAsync(final, new(final.BaseRevision, final.SettingsKey!, Guid.NewGuid(), 7,
            Undo: true, UndoColumn: 2));
        undo.EnsureSuccessStatusCode();
        var reopened = await ResultAsync(undo);
        var before = JsonSerializer.Deserialize<JsonElement>(await undo.Content.ReadAsStringAsync(Ct)).GetProperty("before")[0];
        Assert.Equal("#N/A", before.GetProperty("originalValue").GetString());
        Assert.Equal("null", before.GetProperty("kind").GetString());
        Assert.Equal("value.ExcelError", Assert.Single(reopened.Groups).Code);
        var repaired = await ApplyAsync(reopened, 7, new(2, null));
        var rows = await PublishAsync(repaired, true);
        Assert.Equal(new[] { null, "", "keep" }, Assert.Single(rows));
    }

    [Fact]
    public async Task Workbook_ShouldRejectChangedSourceAfterFirstSuccessfulValidation()
    {
        var analysis = await PreviewWorkbookAsync();
        var first = await ApplyAsync(analysis, 7, new(2, null));
        var final = await ApplyAsync(first, 7, new(3, ""));
        using var validated = await SendAsync(HttpMethod.Post, "/xlsx/validate", new { expectedRevision = final.BaseRevision });
        validated.EnsureSuccessStatusCode();
        var response = await validated.Content.ReadFromJsonAsync<XlsxImportSessionValidationResponse>(Json, Ct);
        Assert.Equal(response!.Plan.ValidatedSourceSha256, response.Plan.CorrectionSourceSha256);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var session = await services.GetRequiredService<AppDbContext>().ImportSessions.SingleAsync(s => s.Id == _session!.Id, Ct);
        var stored = Assert.IsType<XlsxImportPlan>(session.Plan);
        Assert.Equal(response.Plan.CorrectionSourceSha256, stored.CorrectionSourceSha256);

        var storage = services.GetRequiredService<LocalFileStorage>();
        await storage.DeleteAsync(session.SourceStorageKey, Ct);
        var replacement = XlsxImportSessionTests.CreateWorkbook(("Sales", null,
            "<sheetData><row r=\"7\"><c r=\"B7\"><v>9</v></c></row></sheetData>"));
        await storage.SaveAsync(session.SourceStorageKey, new MemoryStream(replacement), Ct);
        using var second = await SendAsync(HttpMethod.Post, "/xlsx/validate", new { expectedRevision = response.Revision });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        Assert.Equal("InvalidWorkbook", (await second.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("csv", ',')]
    [InlineData("tsv", '\t')]
    public async Task Correction_ShouldRejectUnchangedCellAndPreserveIndependentUndo(
        string format,
        char delimiter)
    {
        var input = $"A{delimiter}B{delimiter}C\n"
                    + $"wrong{delimiter}keep{delimiter}bad\n";

        var analysis = await PreviewAsync(
            format, input, delimiter, '"', '"');

        var corrected = await ApplyAsync(
            analysis, 2, new(1, "7"));

        using var unchanged = await EditAsync(
            corrected,
            new(
                corrected.BaseRevision,
                corrected.SettingsKey!,
                Guid.NewGuid(),
                2,
                new(3, "bad")
            )
        );

        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            unchanged.StatusCode
        );

        using var wholeRecord = await EditAsync(
            corrected,
            new(
                corrected.BaseRevision,
                corrected.SettingsKey!,
                Guid.NewGuid(),
                2,
                Fields: ["7", "keep", "8"]
            )
        );

        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            wholeRecord.StatusCode
        );

        using var undo = await EditAsync(
            corrected,
            new(
                corrected.BaseRevision,
                corrected.SettingsKey!,
                Guid.NewGuid(),
                2,
                Undo: true,
                UndoColumn: 1
            )
        );

        undo.EnsureSuccessStatusCode();

        var reopened = await ResultAsync(undo);

        Assert.Equal(
            2L,
            Assert.Single(reopened.Groups).Occurrences
        );
    }

    private async Task<ImportAnalysisStatus> PreviewWorkbookAsync()
    {
        var bytes = XlsxImportSessionTests.CreateWorkbook(("Sales", null, """
            <sheetData><row r="7">
            <c r="B7" t="e"><v>#N/A</v></c>
            <c r="C7" t="e"><v>#VALUE!</v></c>
            </row></sheetData>
            """));
        await UploadAsync("xlsx", bytes);
        using var preview = await SendAsync(HttpMethod.Post, "/xlsx/preview",
            new XlsxImportSessionPreviewRequest(_session!.Revision,
                new XlsxPreviewConfigurationRequest("Sales", new(7, 7, 2, 4), false)));
        preview.EnsureSuccessStatusCode();
        var id = Guid.NewGuid();
        using var validation = await SendAsync(HttpMethod.Post, "/xlsx/validate?analysisId=" + id,
            new XlsxImportSessionValidationRequest(_session.Revision + 1, ["VARCHAR", "VARCHAR", "VARCHAR"],
                [new(7, 4, "keep")]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);
        return await StatusAsync(id);
    }

    private async Task<ImportAnalysisStatus> PreviewAsync(string format, string text, char delimiter,
        char? quote, char? escape)
    {
        await UploadAsync(format, Encoding.UTF8.GetBytes(text));
        var config = new CsvPreviewConfigurationRequest(delimiter, CsvFileEncoding.Utf8, true, quote, escape, false);
        using var preview = await SendAsync(HttpMethod.Post, "/preview",
            new ImportSessionPreviewRequest(_session!.Revision, config, ["A", "B", "C"]));
        preview.EnsureSuccessStatusCode();
        var id = Guid.NewGuid();
        using var validation = await SendAsync(HttpMethod.Post, "/validate?analysisId=" + id,
            new ImportSessionValidationRequest(_session.Revision + 1, ["BIGINT", "VARCHAR", "BIGINT"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);
        return await StatusAsync(id);
    }

    private async Task UploadAsync(string format, byte[] bytes)
    {
        _bytes = bytes;
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent(bytes), "file", "data." + format);
        using var upload = await SendAsync(HttpMethod.Post, "/" + format, multipart);
        upload.EnsureSuccessStatusCode();
        _session = await upload.Content.ReadFromJsonAsync<ImportSessionResponse>(Json, Ct);
        _url += "/" + _session!.Id;
    }

    private static async Task<ImportAnalysisStatus> ResultAsync(HttpResponseMessage response)
    {
        var result = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Ct));
        return result.GetProperty("analysis").Deserialize<ImportAnalysisStatus>(Json)!;
    }

    private async Task<ImportAnalysisStatus> StatusAsync(Guid id)
    {
        using var result = await SendAsync(HttpMethod.Get, "/analyses/" + id);
        result.EnsureSuccessStatusCode();
        return (await result.Content.ReadFromJsonAsync<ImportAnalysisStatus>(Json, Ct))!;
    }

    private async Task<ImportAnalysisStatus> ApplyAsync(ImportAnalysisStatus previous, long row,
        StructuredCell? cell = null, string?[]? fields = null, bool discard = false)
    {
        var id = Guid.NewGuid();
        using var response = await EditAsync(previous, new(previous.BaseRevision, previous.SettingsKey!, id,
            row, cell, fields, discard));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(previous.BaseRevision + 1, result.GetProperty("revision").GetInt64());
        Assert.Equal(id, result.GetProperty("analysis").GetProperty("analysisId").GetGuid());
        Assert.NotEmpty(result.GetProperty("before").EnumerateArray());
        var next = await StatusAsync(id);
        Assert.NotEqual(previous.SettingsKey, next.SettingsKey);
        return next;
    }

    private Task<HttpResponseMessage> EditAsync(ImportAnalysisStatus previous, StructuredCorrection body, Guid? owner = null) =>
        SendAsync(HttpMethod.Post, $"/analyses/{previous.AnalysisId}/corrections", body, owner);

    private async Task<List<string?[]>> PublishAsync(ImportAnalysisStatus draft, bool xlsx)
    {
        using var blocked = await SendAsync(HttpMethod.Post, "/confirm", new ConfirmImportSessionRequest(draft.BaseRevision, "Data"));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var validate = await SendAsync(HttpMethod.Post, xlsx ? "/xlsx/validate" : "/validate",
            new { expectedRevision = draft.BaseRevision });
        Assert.True(validate.IsSuccessStatusCode, await validate.Content.ReadAsStringAsync(Ct));
        var validated = await validate.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var revision = validated.GetProperty("revision").GetInt64();
        var confirmation = new ConfirmImportSessionRequest(revision, "Data");
        using var confirm = await SendAsync(HttpMethod.Post, "/confirm", confirmation);
        Assert.Equal(HttpStatusCode.Accepted, confirm.StatusCode);
        var result = await confirm.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(Json, Ct);
        using var again = await SendAsync(HttpMethod.Post, "/confirm", confirmation);
        Assert.Equal(result, await again.Content.ReadFromJsonAsync<ConfirmImportSessionResponse>(Json, Ct));

        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        Assert.True(await services.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(Ct));
        var db = services.GetRequiredService<AppDbContext>();
        var version = await db.DatasetVersions.AsNoTracking().SingleAsync(v => v.Id == result!.DatasetVersionId, Ct);
        Assert.Equal(DatasetVersionStatus.Ready, version.Status);
        if (!xlsx)
        {
            var artifact = await db.ValidatedImportArtifacts.AsNoTracking().SingleAsync(a => a.SessionId == _session!.Id, Ct);
            Assert.Equal(3, artifact.PlanFingerprintVersion);
            Assert.Equal(artifact.StorageKey, version.StorageKey);
        }
        return await services.GetRequiredService<LocalFileStorage>().ExecuteWithReadLeaseAsync(
            version.StorageKey!, async (path, ct) =>
            {
                await using var connection = new DuckDBConnection("DataSource=:memory:");
                await connection.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT * FROM read_parquet($p)";
                command.Parameters.Add(new DuckDBParameter("p", DuckDbPath.ForFile(path)));
                await using var reader = await command.ExecuteReaderAsync(ct);
                var rows = new List<string?[]>();
                while (await reader.ReadAsync(ct))
                    rows.Add(Enumerable.Range(0, reader.FieldCount)
                        .Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i).ToString()).ToArray());
                return rows;
            }, Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, Guid? owner = null)
    {
        using var request = new HttpRequestMessage(method, _url + path);
        request.Headers.Add(TestAuthHandler.UserIdHeader, (owner ?? _owner).ToString());
        request.Headers.Add("X-Aperture-Request", "fetch");
        if (body is not null)
            request.Content = body as HttpContent ?? JsonContent.Create(body, options: Json);
        return await fixture.Client.SendAsync(request, Ct);
    }
}

