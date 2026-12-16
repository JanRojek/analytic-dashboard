using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportSessionLifecycleTests : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFixture _fixture;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public ImportSessionLifecycleTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task UploadAndCancel_ShouldPreserveSourceAndOnlyAllowOwnerToReadOrCancel()
    {
        var ownerId = Guid.NewGuid();
        var resourceOwnerId = ownerId;
        var source = Encoding.UTF8.GetBytes("Name;Amount\r\nAlice;10\r\n");
        var url = $"/datasets/import-sessions";


        using var upload = CreateRequest(HttpMethod.Post, $"{url}/csv", ownerId);
        var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent(source), "file", "sales.csv");
        upload.Content = multipart;

        using var uploadResponse = await _fixture.Client.SendAsync(upload, CancellationToken);

        Assert.Equal(HttpStatusCode.Created, uploadResponse.StatusCode);

        var session = await uploadResponse.Content.ReadFromJsonAsync<ImportSessionResponse>(
            JsonOptions,
            CancellationToken
        );

        Assert.NotNull(session);
        Assert.Equal($"/datasets/import-sessions/{session.Id}", uploadResponse.Headers.Location?.ToString());
        Assert.Equal(ImportSessionStatus.Ready, session.Status);
        Assert.Equal(1L, session.Revision);
        Assert.Equal("sales.csv", session.OriginalFileName);
        Assert.Equal(source.Length, session.FileSizeBytes);

        Guid datasetId;
        string storageKey;

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

            var stored = await context.ImportSessions.SingleAsync(
                item => item.Id == session.Id,
                CancellationToken
            );

            Assert.Equal(ownerId, stored.OwnerId);

            datasetId = stored.DatasetId;
            storageKey = stored.SourceStorageKey;

            Assert.False(await context.Datasets.AnyAsync(
                item => item.Id == datasetId,
                CancellationToken
            ));
            Assert.False(await context.ImportJobs.AnyAsync(
                item => item.DatasetVersionId == stored.DatasetVersionId,
                CancellationToken
            ));

            await using var stream = await storage.OpenReadAsync(storageKey, CancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, CancellationToken);

            Assert.Equal(source, buffer.ToArray());
        }

        using var get = CreateRequest(HttpMethod.Get, $"{url}/{session.Id}", ownerId);
        using var getResponse = await _fixture.Client.SendAsync(get, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        var foreignOwnerId = Guid.NewGuid();
        using var foreignGet = CreateRequest(
            HttpMethod.Get,
            $"{url}/{session.Id}",
            foreignOwnerId
        );
        using var foreignGetResponse = await _fixture.Client.SendAsync(
            foreignGet,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.NotFound, foreignGetResponse.StatusCode);

        using var foreignDelete = CreateRequest(
            HttpMethod.Delete,
            $"{url}/{session.Id}",
            foreignOwnerId
        );
        using var foreignResponse = await _fixture.Client.SendAsync(
            foreignDelete,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

            var stored = await context.ImportSessions.SingleAsync(
                item => item.Id == session.Id,
                CancellationToken
            );

            Assert.Equal(session.Status, stored.Status);
            Assert.Equal(session.Revision, stored.Revision);
            Assert.True(await storage.ExistsAsync(storageKey, CancellationToken));
            Assert.False(await context.StorageCleanupJobs.AnyAsync(
                item => item.DatasetId == datasetId,
                CancellationToken
            ));
        }

        using var delete = CreateRequest(HttpMethod.Delete, $"{url}/{session.Id}", ownerId);
        using var deleteResponse = await _fixture.Client.SendAsync(delete, CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        await using (var verificationScope = _fixture.Services.CreateAsyncScope())
        {
            var context = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();

            Assert.False(await context.ImportSessions.AnyAsync(
                item => item.Id == session.Id,
                CancellationToken
            ));
            Assert.True(await context.StorageCleanupJobs.AnyAsync(
                item => item.DatasetId == datasetId,
                CancellationToken
            ));
        }

        await ProcessCleanupAsync();

        await using var finalScope = _fixture.Services.CreateAsyncScope();
        var finalStorage = finalScope.ServiceProvider.GetRequiredService<IFileStorage>();

        Assert.False(await finalStorage.ExistsAsync(storageKey, CancellationToken));
    }

    [Fact]
    public async Task ExpirationAndCancellation_ShouldScheduleCleanupForUnconfirmedSources()
    {
        var resourceOwnerId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var expired = new ImportSession(
            resourceOwnerId,
            ImportSourceFormat.Csv,
            "expired.csv",
            4,
            now.AddHours(-2),
            TimeSpan.FromHours(1)
        );
        var active = new ImportSession(
            resourceOwnerId,
            ImportSourceFormat.Csv,
            "active.csv",
            4,
            now,
            TimeSpan.FromHours(24)
        );
        active.MarkReady(now);

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();

            context.ImportSessions.AddRange(expired, active);

            await context.SaveChangesAsync(CancellationToken);

            foreach (var session in new[] { expired, active })
            {
                await using var source = new MemoryStream("a,b\n"u8.ToArray());
                await storage.SaveAsync(session.SourceStorageKey, source, CancellationToken);
            }
        }

        await using (var expirationScope = _fixture.Services.CreateAsyncScope())
        {
            var store = expirationScope.ServiceProvider
                .GetRequiredService<IImportSessionLifecycleStore>();

            Assert.True(await store.ExpireNextAsync(CancellationToken));
        }

        await using (var deletionScope = _fixture.Services.CreateAsyncScope())
        {
            var context = deletionScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deletionStore = deletionScope.ServiceProvider
                .GetRequiredService<IImportSessionLifecycleStore>();

            Assert.False(await context.ImportSessions.AnyAsync(
                item => item.Id == expired.Id,
                CancellationToken
            ));
            Assert.True(await context.ImportSessions.AnyAsync(
                item => item.Id == active.Id,
                CancellationToken
            ));
            Assert.True(await context.StorageCleanupJobs.AnyAsync(
                item => item.DatasetId == expired.DatasetId,
                CancellationToken
            ));

            var outcome = await deletionStore.CancelAsync(
                active.Id,
                resourceOwnerId,
                CancellationToken
            );

            Assert.IsType<CancelImportSessionResult.Cancelled>(outcome);
        }

        await ProcessCleanupAsync();

        await using var verificationScope = _fixture.Services.CreateAsyncScope();
        var verificationContext = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var verificationStorage = verificationScope.ServiceProvider.GetRequiredService<IFileStorage>();

        Assert.False(await verificationContext.ImportSessions.AnyAsync(
            item => item.OwnerId == resourceOwnerId,
            CancellationToken
        ));
        Assert.False(await verificationStorage.ExistsAsync(expired.SourceStorageKey, CancellationToken));
        Assert.False(await verificationStorage.ExistsAsync(active.SourceStorageKey, CancellationToken));
    }

    [Fact]
    public async Task ConcurrentReservations_ShouldEnforceOwnerLimit()
    {
        var ownerId = Guid.NewGuid();


        for (var index = 0; index < 4; index++)
        {
            var result = await ReserveAsync(ownerId);
            Assert.IsType<CreateImportSessionResult.Created>(result);
        }

        var results = await Task.WhenAll(
            ReserveAsync(ownerId),
            ReserveAsync(ownerId)
        );

        Assert.Single(results.OfType<CreateImportSessionResult.Created>());
        Assert.Single(results.OfType<CreateImportSessionResult.LimitReached>());

        await using (var scope = _fixture.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var activeCount = await context.ImportSessions.CountAsync(
                session => session.OwnerId == ownerId,
                CancellationToken
            );

            Assert.Equal(5, activeCount);
        }


    }

    [Theory]
    [InlineData("sales.xlsx")]
    [InlineData("sales.tsv")]
    [InlineData("sales.json")]
    [InlineData("sales")]
    public async Task Upload_ShouldRejectFileExtensionNotMatchingSourceFormat(
        string fileName)
    {
        var ownerId = Guid.NewGuid();

        using var upload = CreateRequest(
            HttpMethod.Post,
            "/datasets/import-sessions/csv",
            ownerId
        );

        var multipart = new MultipartFormDataContent();

        multipart.Add(
            new ByteArrayContent(Encoding.UTF8.GetBytes("Id,Name\n1,Alice")),
            "file",
            fileName
        );

        upload.Content = multipart;

        using var response = await _fixture.Client.SendAsync(
            upload,
            CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        await using var scope = _fixture.Services.CreateAsyncScope();

        var context = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        Assert.False(await context.ImportSessions.AnyAsync(
            session => session.OwnerId == ownerId,
            CancellationToken
        ));
    }

    private async Task<CreateImportSessionResult> ReserveAsync(Guid resourceOwnerId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IImportSessionLifecycleStore>();

        return await store.CreateAsync(
            resourceOwnerId,
            ImportSourceFormat.Csv,
            "sales.csv",
            4,
            CancellationToken
        );
    }

    private async Task ProcessCleanupAsync()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<StorageCleanupProcessor>();

        for (var index = 0; index < 20; index++)
        {
            if (!await processor.ProcessNextAsync(CancellationToken))
            {
                return;
            }
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, Guid ownerId)
    {
        var request = new HttpRequestMessage(method, url);

        request.Headers.Add(TestAuthHandler.UserIdHeader, ownerId.ToString());
        request.Headers.Add("X-Aperture-Request", "fetch");

        return request;
    }
}
