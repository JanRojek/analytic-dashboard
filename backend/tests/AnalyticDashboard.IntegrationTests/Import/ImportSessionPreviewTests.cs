using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Projects.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportSessionPreviewTests : IClassFixture<ApiFixture>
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

    [Fact]
    public async Task Preview_ShouldDetectDialectAndPreserveMultilineValues()
    {
        var project = new Project(Guid.NewGuid(), "CSV preview");

        var bytes = Encoding.UTF8.GetBytes(
            "Name;Amount;Note\r\nAlice;10;\"hello;world\"\r\nBob;20;\"line1\nline2\"\r\n"
        );

        await AddProjectAsync(project);

        try
        {
            var session = await UploadAsync(project, bytes);
            var url = PreviewUrl(project, session);

            var body = new ImportSessionPreviewRequest(session.Revision, null);

            using var response = await PreviewAsync(project.OwnerId, url, body);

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
            await DeleteProjectAsync(project);
        }
    }

    [Fact]
    public async Task Preview_ShouldReconfigureEncodingWithoutChangingSourceOrAcceptingStaleRevision()
    {
        var project = new Project(Guid.NewGuid(), "CSV preview Windows-1250");

        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;
        var bytes = encoding.GetBytes("Code;City;Value\n001;Łódź;\"\"\n002;Żary;\n");

        await AddProjectAsync(project);

        try
        {
            var session = await UploadAsync(project, bytes);
            var url = PreviewUrl(project, session);

            var configuration = new CsvPreviewConfigurationRequest(
                ';',
                CsvFileEncoding.Windows1250,
                true,
                '"',
                '"',
                true
            );

            using var response = await PreviewAsync(
                project.OwnerId,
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
                project.OwnerId,
                url,
                new ImportSessionPreviewRequest(session.Revision, null)
            );

            Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);

            using var reconfiguredResponse = await PreviewAsync(
                project.OwnerId,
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
            await DeleteProjectAsync(project);
        }
    }

    private async Task AddProjectAsync(Project project)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        context.Projects.Add(project);
        await context.SaveChangesAsync(CancellationToken);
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

    private async Task<ImportSessionResponse> UploadAsync(Project project, byte[] bytes)
    {
        using var request = CreateRequest(
            project.OwnerId,
            $"/projects/{project.Id}/datasets/import-sessions/csv"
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

    private static string PreviewUrl(Project project, ImportSessionResponse session)
    {
        return $"/projects/{project.Id}/datasets/import-sessions/{session.Id}/preview";
    }
}
