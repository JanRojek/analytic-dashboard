using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed partial class ImportSessionPreviewTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkspaceAnalysis_ShouldKeepFailedDraftUnconfirmableAndReuseOnlyTheSuccessfulRevision(bool expire)
    {
        var owner = Guid.NewGuid();
        try
        {
            var bytes = Encoding.UTF8.GetBytes("A,B\n" + string.Concat(Enumerable.Repeat("x,y\n", 140)));
            var session = await UploadAsync(owner, bytes);
            var url = $"/datasets/import-sessions/{session.Id}";
            var settings = new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, true, '"', '"', false);
            using var preview = await PreviewAsync(owner, url + "/preview", new(session.Revision, settings, ["A", "B"]));
            preview.EnsureSuccessStatusCode();
            var revision = session.Revision + 1;
            var badId = Guid.NewGuid();
            using var bad = await Send(HttpMethod.Post, "/validate?analysisId=" + badId,
                new ImportSessionValidationRequest(revision, ["BIGINT", "BIGINT"]));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
            using var late = await Send(HttpMethod.Get, $"/analyses/{badId}/groups/value.TypeMismatch/records?start=139");
            var page = await late.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("[141]", page.GetProperty("rows").GetRawText());
            Assert.Equal(280, page.GetProperty("occurrences").GetInt32());
            using var rejected = await Send(HttpMethod.Post, "/confirm", new ConfirmImportSessionRequest(revision, "Data"));
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            var id = Guid.NewGuid();
            using var good = await Send(HttpMethod.Post, "/validate?analysisId=" + id,
                new ImportSessionValidationRequest(revision, ["VARCHAR", "VARCHAR"]));
            good.EnsureSuccessStatusCode();
            var validated = (await good.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("revision").GetInt64();
            using var summary = await Send(HttpMethod.Get, "/analyses/" + id);
            var result = await summary.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal(validated, result.GetProperty("validatedRevision").GetInt64());
            Assert.Equal("complete", result.GetProperty("state").GetString());
            Assert.Equal(0, result.GetProperty("indexBytes").GetInt32());
            Assert.Equal(64, result.GetProperty("settingsKey").GetString()!.Length);
            if (expire)
            {
                await using var scope = _fixture.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTime.UtcNow;
                await db.ImportSessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.CreatedAtUtc, now.AddHours(-2))
                    .SetProperty(s => s.ExpiresAtUtc, now.AddHours(-1)), CancellationToken);
            }
            else
            {
                using var cancelled = await Send(HttpMethod.Delete, "");
                Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
            }
            using var hidden = await Send(HttpMethod.Get, "/analyses/" + id);
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

            async Task<HttpResponseMessage> Send(HttpMethod method, string suffix, object? body = null)
            {
                using var request = CreateRequest(owner, url + suffix);
                request.Method = method;
                if (body is not null)
                    request.Content = JsonContent.Create(body, options: JsonOptions);
                return await _fixture.Client.SendAsync(request, CancellationToken);
            }
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceAnalysis_ShouldPageCertifiedRowsAndFenceResults(bool uncertain)
    {
        var owner = Guid.NewGuid();
        var prefix = "A,B,C\n" + string.Concat(Enumerable.Repeat("1,2,ok\n", 130));
        var input = prefix + "7\n8,9,,\"\",extra\nx,y,\"line,one\nline two\"\n" +
            "x,300,z\nx,y,last\n" + (uncertain ? "1,\"unfinished\n9,9,ignored" : "");
        try
        {
            var session = await UploadAsync(owner, Encoding.UTF8.GetBytes(input));
            var url = $"/datasets/import-sessions/{session.Id}";
            var settings = new CsvPreviewConfigurationRequest(',', CsvFileEncoding.Utf8, true, '"', '"', false);
            using var preview = await PreviewAsync(owner, url + "/preview", new(session.Revision, settings, ["A", "B", "C"]));
            preview.EnsureSuccessStatusCode();
            var revision = (await preview.Content.ReadFromJsonAsync<ImportSessionPreviewResponse>(JsonOptions, CancellationToken))!.Revision;
            var id = Guid.NewGuid();
            var analysis = url + "/analyses/" + id;
            using var validate = CreateRequest(owner, url + "/validate?analysisId=" + id);
            validate.Content = JsonContent.Create(new ImportSessionValidationRequest(revision, ["TINYINT", "TINYINT", "VARCHAR"]));
            using var validation = await _fixture.Client.SendAsync(validate, CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, validation.StatusCode);
            var status = await Read("");
            Assert.Equal(uncertain ? "partial" : "complete", status.GetProperty("state").GetString());
            var groups = status.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("code").GetString()!);
            var type = groups["value.TypeMismatch"];
            Assert.Equal(5, type.GetProperty("occurrences").GetInt32());
            Assert.Equal(3, type.GetProperty("records").GetInt32());
            Assert.Equal(2, groups["structure.MissingFields"].GetProperty("occurrences").GetInt32());
            Assert.Equal(2, groups["structure.ExtraFields"].GetProperty("occurrences").GetInt32());
            Assert.Equal(1, groups["value.NumericOutOfRange"].GetProperty("records").GetInt32());
            Assert.Equal("[134,135]", (await Read("/groups/value.TypeMismatch/records?count=2")).GetProperty("rows").GetRawText());
            Assert.Equal("[136]", (await Read("/groups/value.TypeMismatch/records?start=2")).GetProperty("rows").GetRawText());
            Assert.Equal("missing", (await Read("/records/132/cells/3")).GetProperty("kind").GetString());
            Assert.Equal("null", (await Read("/records/133/cells/3")).GetProperty("kind").GetString());
            Assert.Equal("emptyText", (await Read("/records/133/cells/4")).GetProperty("kind").GetString());
            Assert.Equal("extra", (await Read("/records/133/cells/5")).GetProperty("value").GetString());
            Assert.Equal("line,one\nline two", (await Read("/records/134/cells/3")).GetProperty("value").GetString());
            if (uncertain)
            {
                Assert.False(status.GetProperty("scanComplete").GetBoolean());
                Assert.Contains("structure.UnclosedQuote", groups.Keys);
            }
            using var foreign = CreateRequest(Guid.NewGuid(), analysis);
            foreign.Method = HttpMethod.Get;
            using var forbidden = await _fixture.Client.SendAsync(foreign, CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);

            using var changed = await PreviewAsync(owner, url + "/preview", new(revision, settings, ["A", "B", "C"]));
            changed.EnsureSuccessStatusCode();
            Assert.Equal("stale", (await Read("")).GetProperty("state").GetString());

            async Task<JsonElement> Read(string suffix)
            {
                using var request = CreateRequest(owner, analysis + suffix);
                request.Method = HttpMethod.Get;
                using var result = await _fixture.Client.SendAsync(request, CancellationToken);
                result.EnsureSuccessStatusCode();
                return await result.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            }
        }
        finally
        {
            await CleanupSessionsAsync(owner);
        }
    }
}

