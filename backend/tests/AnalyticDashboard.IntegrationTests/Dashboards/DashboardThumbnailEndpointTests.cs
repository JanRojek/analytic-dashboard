using System.Buffers.Binary;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

using AnalyticDashboard.Api.Contracts.Auth;
using AnalyticDashboard.Api.Contracts.Dashboards;
using AnalyticDashboard.Api.Contracts.Widgets;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Identity;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using SkiaSharp;

namespace AnalyticDashboard.IntegrationTests.Dashboards;

public sealed class DashboardThumbnailEndpointTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task CookieAuthenticationAllowsPrivateRevalidationUnlessTheCookieIsRefreshed()
    {
        var clock = new TestClock();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var factory = new CustomWebApplicationFactory(
            db.Database.GetConnectionString()!, useTestAuthentication: false);
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
            {
                options.TimeProvider = clock;
                options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
            });
            services.Configure<SecurityStampValidatorOptions>(options => options.TimeProvider = clock);
        }));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        await using var authScope = host.Services.CreateAsyncScope();
        var manager = authScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"thumbnail-{Guid.NewGuid()}@example.com";
        const string password = "Valid-password!123";
        var user = new ApplicationUser
        {
            Email = email,
            UserName = email,
            DisplayName = "Thumbnail owner",
            EmailConfirmed = true
        };
        Assert.True((await manager.CreateAsync(user, password)).Succeeded);
        var (dashboard, _, _) = await SeedAsync(user.Id);
        var publication = await PublishAsync(dashboard, 0, null, CreateImage());
        var path = $"{ThumbnailPath(dashboard)}?publicationId={publication:D}";
        using var login = await client.PostAsJsonAsync("/auth/login", new LoginUserRequest(email, password, false), Token);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        clock.Advance(TimeSpan.FromSeconds(1));

        using var read = await client.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        AssertRevalidatesPrivately(read);
        Assert.False(read.Headers.Contains("Set-Cookie"));
        var etag = Assert.IsType<EntityTagHeaderValue>(read.Headers.ETag);
        client.DefaultRequestHeaders.IfNoneMatch.Add(etag);

        using var cached = await client.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        AssertRevalidatesPrivately(cached);
        Assert.Equal(etag, cached.Headers.ETag);
        Assert.False(cached.Headers.Contains("Set-Cookie"));

        clock.Advance(TimeSpan.FromMinutes(6));
        using var refreshed = await client.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.NotModified, refreshed.StatusCode);
        Assert.True(refreshed.Headers.CacheControl?.NoStore);
        Assert.True(refreshed.Headers.Contains("Set-Cookie"));

        clock.Advance(TimeSpan.FromSeconds(1));
        using var me = await client.GetAsync("/auth/me", Token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.True(me.Headers.Contains("Set-Cookie"));
        Assert.True(me.Headers.CacheControl?.NoStore);

        Assert.True((await manager.UpdateSecurityStampAsync(user)).Succeeded);
        clock.Advance(TimeSpan.FromSeconds(1));
        using var revoked = await client.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.True(revoked.Headers.CacheControl?.NoStore);
        Assert.Null(revoked.Headers.ETag);
    }

    private static void AssertRevalidatesPrivately(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.False(response.Headers.CacheControl?.NoStore);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }

    [Fact]
    public async Task PublishedImageIsPrivateVersionedAndRemainsCurrentAfterAnIdenticalPutOrRename()
    {
        var (dashboard, _, widget) = await SeedAsync();
        var original = await SnapshotAsync(dashboard);
        var image = CreateImage();

        var publicationId = await PublishAsync(dashboard, original.VisualRevision, null, image);
        var published = await SnapshotAsync(dashboard);
        Assert.Equal(publicationId, published.ThumbnailPublicationId);
        Assert.Equal(original.Revision, published.Revision);
        Assert.Equal(original.VisualRevision, published.VisualRevision);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var saved = await db.Dashboards.AsNoTracking().SingleAsync(d => d.Id == dashboard.Id, Token);
        Assert.Equal(dashboard.LastUpdatedAtUtc!.Value, saved.LastUpdatedAtUtc!.Value, TimeSpan.FromMilliseconds(1));

        using var list = await SendAsync(HttpMethod.Get, "/dashboards", dashboard.OwnerId);
        var page = await list.Content.ReadFromJsonAsync<GetDashboardsResponse>(Token);
        var listed = Assert.Single(page!.Items);
        Assert.Equal(publicationId, listed.ThumbnailPublicationId);
        Assert.Equal(published.VisualRevision, listed.VisualRevision);

        using var read = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("image/webp", read.Content.Headers.ContentType?.MediaType);
        Assert.True(read.Headers.CacheControl?.Private);
        Assert.True(read.Headers.CacheControl?.NoCache);
        Assert.Equal(image, await read.Content.ReadAsByteArrayAsync(Token));
        var etag = Assert.IsType<EntityTagHeaderValue>(read.Headers.ETag);
        Assert.Equal($"\"{publicationId:D}\"", etag.Tag);

        using var cached = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId, etag: etag);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        using var foreign = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), Guid.NewGuid(), etag: etag);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var foreignUpload = await UploadAsync(
            dashboard, published.VisualRevision, publicationId, image, owner: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, foreignUpload.StatusCode);

        using var same = await SaveWidgetsAsync(dashboard, published.Revision, [WidgetUpdate(widget)]);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var sameResult = await same.Content.ReadFromJsonAsync<UpdateDashboardWidgetsResponse>(Token);
        Assert.Equal(published.Revision + 1, sameResult!.Revision);
        Assert.Equal(published.VisualRevision, sameResult.VisualRevision);
        Assert.Equal(publicationId, sameResult.ThumbnailPublicationId);

        using var rename = await SendAsync(HttpMethod.Patch, $"/dashboards/{dashboard.Id}", dashboard.OwnerId,
            JsonContent.Create(new { name = "Renamed" }));
        Assert.Equal(HttpStatusCode.NoContent, rename.StatusCode);
        using var duplicate = await SendAsync(HttpMethod.Post, $"/dashboards/{dashboard.Id}/duplicate", dashboard.OwnerId,
            JsonContent.Create(new { name = "Copy" }));
        Assert.Equal(HttpStatusCode.Created, duplicate.StatusCode);
        var copy = await duplicate.Content.ReadFromJsonAsync<CreateDashboardResponse>(Token);
        using var copyThumbnail = await SendAsync(HttpMethod.Get, $"/dashboards/{copy!.Id}/thumbnail", dashboard.OwnerId);
        Assert.Equal(HttpStatusCode.NotFound, copyThumbnail.StatusCode);
        var afterRename = await SnapshotAsync(dashboard);
        Assert.Equal(publicationId, afterRename.ThumbnailPublicationId);
        Assert.Equal(published.VisualRevision, afterRename.VisualRevision);

        using var changed = await SaveWidgetsAsync(dashboard, afterRename.Revision,
            [WidgetUpdate(widget) with { Title = "New chart title" }]);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var changedSnapshot = await SnapshotAsync(dashboard);
        Assert.Equal(afterRename.VisualRevision + 1, changedSnapshot.VisualRevision);
        Assert.Null(changedSnapshot.ThumbnailPublicationId);
        using var stale = await UploadAsync(dashboard, published.VisualRevision, null, image);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var invalidated = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId, etag: etag);
        Assert.Equal(HttpStatusCode.NotFound, invalidated.StatusCode);

        var secondId = await PublishAsync(dashboard, changedSnapshot.VisualRevision, null, image);
        using var emptied = await SaveWidgetsAsync(dashboard, changedSnapshot.Revision, []);
        Assert.Equal(HttpStatusCode.OK, emptied.StatusCode);
        var empty = await SnapshotAsync(dashboard);
        Assert.Empty(empty.Widgets);
        Assert.Null(empty.ThumbnailPublicationId);
        using var emptyUpload = await UploadAsync(dashboard, empty.VisualRevision, null, image);
        Assert.Equal(HttpStatusCode.Conflict, emptyUpload.StatusCode);

        await ProcessCleanupAsync();
        var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();
        Assert.False(await storage.ExistsAsync(Key(dashboard, publicationId), Token));
        Assert.False(await storage.ExistsAsync(Key(dashboard, secondId), Token));
    }

    [Fact]
    public async Task StaleUploadsCreateNoCleanupWorkAndAnotherOwnersBacklogDoesNotBlockPublication()
    {
        var (dashboard, _, _) = await SeedAsync();
        var image = CreateImage();
        var current = await PublishAsync(dashboard, 0, null, image);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var stale = await UploadAsync(dashboard, 0, null, [0]);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(current, (await SnapshotAsync(dashboard)).ThumbnailPublicationId);
        Assert.False(await db.StorageCleanupJobs.AnyAsync(job => job.DashboardId == dashboard.Id, Token));

        var (otherDashboard, _, _) = await SeedAsync();
        var backlog = Enumerable.Range(0, 256)
            .Select(_ => StorageCleanupJob.ForDashboardThumbnail(
                otherDashboard.Id, otherDashboard.OwnerId, Guid.NewGuid()))
            .ToArray();
        db.StorageCleanupJobs.AddRange(backlog);
        await db.SaveChangesAsync(Token);
        try
        {
            Assert.NotEqual(current, await PublishAsync(dashboard, 0, current, image));
        }
        finally
        {
            db.StorageCleanupJobs.RemoveRange(backlog);
            await db.SaveChangesAsync(Token);
        }
    }

    [Theory]
    [InlineData("unknown", HttpStatusCode.OK)]
    [InlineData("unknown-oversized", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("short-body", HttpStatusCode.BadRequest)]
    [InlineData("long-body", HttpStatusCode.BadRequest)]
    public async Task UploadBoundsTheBodyWithOrWithoutContentLength(string scenario, HttpStatusCode expected)
    {
        var (dashboard, _, _) = await SeedAsync();
        var image = scenario == "unknown-oversized" ? new byte[ThumbnailImage.MaxBytes + 1] : CreateImage();
        using var body = new UnknownLengthContent(image);
        body.Headers.ContentType = new MediaTypeHeaderValue(ThumbnailImage.ContentType);
        body.Headers.ContentLength = scenario switch
        {
            "short-body" => image.Length + 1,
            "long-body" => image.Length - 1,
            _ => null
        };

        using var response = await SendAsync(
            HttpMethod.Put, ThumbnailPath(dashboard), dashboard.OwnerId, body, revision: 0);

        Assert.Equal(expected, response.StatusCode);
        if (expected != HttpStatusCode.OK)
        {
            Assert.Null((await SnapshotAsync(dashboard)).ThumbnailPublicationId);
        }
    }

    private sealed class UnknownLengthContent(byte[] bytes) : ByteArrayContent(bytes)
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task DecodeCapacityRejectsOnlyEligibleUploadsAndReturnsNoRetryEstimate()
    {
        var (dashboard, _, _) = await SeedAsync();
        var image = CreateImage();
        var limiter = fixture.Services.GetRequiredService<ConcurrencyLimiter>();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        using (var occupied = limiter.AttemptAcquire(4))
        {
            Assert.True(occupied.IsAcquired);
            using var foreign = await UploadAsync(dashboard, 0, null, image, owner: Guid.NewGuid());
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            using var busy = await UploadAsync(dashboard, 0, null, image);
            Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
            Assert.Null(busy.Headers.RetryAfter);
            Assert.False(await db.StorageCleanupJobs.AnyAsync(job => job.DashboardId == dashboard.Id, Token));
        }

        await PublishAsync(dashboard, 0, null, image);
    }

    [Theory]
    [InlineData("size", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("mime", HttpStatusCode.UnsupportedMediaType)]
    [InlineData("png", HttpStatusCode.BadRequest)]
    [InlineData("dimensions", HttpStatusCode.BadRequest)]
    [InlineData("corrupt", HttpStatusCode.BadRequest)]
    [InlineData("animation", HttpStatusCode.BadRequest)]
    public async Task InvalidUploadsNeverPublish(string problem, HttpStatusCode status)
    {
        var (dashboard, _, _) = await SeedAsync();
        var image = problem switch
        {
            "size" => new byte[ThumbnailImage.MaxBytes + 1],
            "png" => CreateImage(format: SKEncodedImageFormat.Png),
            "dimensions" => CreateImage(width: 959),
            "corrupt" => Corrupt(CreateImage()),
            "animation" => AsAnimated(CreateImage()),
            _ => CreateImage()
        };

        using var response = await UploadAsync(dashboard, 0, null, image, problem == "mime" ? "image/png" : "image/webp");
        Assert.Equal(status, response.StatusCode);
        Assert.Null((await SnapshotAsync(dashboard)).ThumbnailPublicationId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParallelUploadsUseCompareAndSwapAndCleanupRetainsTheWinner(bool replaceExisting)
    {
        var (dashboard, _, _) = await SeedAsync();
        var image = CreateImage();
        Guid? previous = replaceExisting ? await PublishAsync(dashboard, 0, null, image) : null;

        var responses = await Task.WhenAll(
            UploadAsync(dashboard, 0, previous, image),
            UploadAsync(dashboard, 0, previous, image)
        );
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await ProcessCleanupAsync();
        var current = (await SnapshotAsync(dashboard)).ThumbnailPublicationId!.Value;
        Assert.NotEqual(previous, current);
        using var currentResponse = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId);
        Assert.Equal(HttpStatusCode.OK, currentResponse.StatusCode);
        if (previous is { } replaced)
        {
            using var old = await SendAsync(
                HttpMethod.Get, $"{ThumbnailPath(dashboard)}?publicationId={replaced}", dashboard.OwnerId);
            Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        }

        await using var scope = fixture.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();
        await storage.DeleteAsync(Key(dashboard, current), Token);
        using var missing = await SendAsync(
            HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId, etag: currentResponse.Headers.ETag);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        await storage.SaveAsync(Key(dashboard, current), new MemoryStream(new byte[image.Length]), Token);
        using var corrupt = await SendAsync(
            HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId, etag: currentResponse.Headers.ETag);
        Assert.Equal(HttpStatusCode.NotFound, corrupt.StatusCode);
        using var deleted = await SendAsync(HttpMethod.Delete, $"/dashboards/{dashboard.Id}", dashboard.OwnerId);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await ProcessCleanupAsync();
        Assert.False(await storage.ExistsAsync(Key(dashboard, current), Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingDashboardOrDatasetFencesAnUploadThatAlreadyWroteItsFile(bool deleteDataset)
    {
        var (dashboard, dataset, _) = await SeedAsync();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();
        var pause = new PauseBeforePublication(new OwnerWriteTransactionFactory(db));
        var store = CreateStore(db, storage, pause);
        var upload = store.PublishAsync(dashboard.Id, dashboard.OwnerId, 0, null, CreateImage(), Token);

        try
        {
            await pause.Reached.Task.WaitAsync(Token);
            var candidate = await db.StorageCleanupJobs.AsNoTracking()
                .SingleAsync(job => job.DashboardId == dashboard.Id, Token);
            var key = Key(dashboard, candidate.ThumbnailPublicationId!.Value);
            Assert.True(await storage.ExistsAsync(key, Token));
            if (!deleteDataset)
            {
                await ProcessCleanupAsync();
                Assert.True(await storage.ExistsAsync(key, Token));
                Assert.Equal(1, await db.StorageCleanupJobs
                    .Where(job => job.Id == candidate.Id)
                    .Select(job => job.AttemptCount)
                    .SingleAsync(Token));
            }

            var target = deleteDataset ? $"/datasets/{dataset.Id}" : $"/dashboards/{dashboard.Id}";
            using var deletion = await SendAsync(HttpMethod.Delete, target, dashboard.OwnerId);
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }

        var result = await upload;
        if (deleteDataset)
        {
            Assert.IsType<DashboardThumbnailPublicationResult.Conflict>(result);
            var detached = await SnapshotAsync(dashboard);
            Assert.Equal(1, detached.VisualRevision);
            Assert.Null(detached.ThumbnailPublicationId);
            Assert.Null(Assert.Single(detached.Widgets).DatasetId);
        }
        else
        {
            Assert.IsType<DashboardThumbnailPublicationResult.NotFound>(result);
        }

        using var read = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        await db.StorageCleanupJobs.Where(job => job.DashboardId == dashboard.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.NextAttemptAtUtc, DateTime.UnixEpoch), Token);
        await ProcessCleanupAsync();
        Assert.False(await db.StorageCleanupJobs.AnyAsync(job => job.DashboardId == dashboard.Id, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupRecoversAnAbandonedFileAndRetainsAnUnacknowledgedCommit(bool committed)
    {
        var (dashboard, _, _) = await SeedAsync();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<LocalFileStorage>();
        var fault = new PublicationCommitFault(committed);
        await using var writer = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(db.Database.GetConnectionString())
            .AddInterceptors(fault)
            .Options);
        var store = CreateStore(writer, storage, new OwnerWriteTransactionFactory(writer));
        var upload = store.PublishAsync(dashboard.Id, dashboard.OwnerId, 0, null, CreateImage(), Token);

        if (committed)
        {
            var result = Assert.IsType<DashboardThumbnailPublicationResult.Published>(await upload);
            await ProcessCleanupAsync();
            Assert.True(await storage.ExistsAsync(Key(dashboard, result.PublicationId), Token));
            using var read = await SendAsync(HttpMethod.Get, ThumbnailPath(dashboard), dashboard.OwnerId);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var deletion = await SendAsync(HttpMethod.Delete, $"/dashboards/{dashboard.Id}", dashboard.OwnerId);
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
            await ProcessCleanupAsync();
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => upload);
            var candidate = await db.StorageCleanupJobs.AsNoTracking()
                .SingleAsync(job => job.DashboardId == dashboard.Id, Token);
            var key = Key(dashboard, candidate.ThumbnailPublicationId!.Value);
            Assert.True(await storage.ExistsAsync(key, Token));
            await ProcessCleanupAsync();
            Assert.False(await storage.ExistsAsync(key, Token));
        }

        Assert.False(await db.StorageCleanupJobs.AnyAsync(job => job.DashboardId == dashboard.Id, Token));
    }

    private DashboardThumbnailStore CreateStore(
        AppDbContext context, LocalFileStorage storage, IOwnerWriteTransactionFactory transactions) =>
        new(context, storage, transactions, fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<DashboardThumbnailStore>.Instance);

    private async Task<(Dashboard, Dataset, Widget)> SeedAsync(Guid? ownerId = null)
    {
        var dashboard = new Dashboard(ownerId ?? Guid.NewGuid(), "Sales");
        var dataset = new Dataset(dashboard.OwnerId, "Source");
        var widget = new Widget(
            dashboard.Id, dataset.Id, WidgetType.LineChart, "Trend", "Date", "Revenue",
            AggregationType.Sum, new WidgetLayout(0, 0, 12, 20)
        );
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(dashboard, dataset, widget);
        await db.SaveChangesAsync(Token);
        return (dashboard, dataset, widget);
    }

    private async Task ProcessCleanupAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<StorageCleanupProcessor>();
        while (await processor.ProcessNextAsync(Token)) {}
    }

    private async Task<Guid> PublishAsync(Dashboard dashboard, long revision, Guid? previous, byte[] image)
    {
        using var response = await UploadAsync(dashboard, revision, previous, image);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DashboardThumbnailResponse>(Token))!.PublicationId;
    }

    private Task<HttpResponseMessage> UploadAsync(
        Dashboard dashboard, long revision, Guid? previous, byte[] image, string mime = "image/webp", Guid? owner = null)
    {
        var body = new ByteArrayContent(image);
        body.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return SendAsync(HttpMethod.Put, ThumbnailPath(dashboard), owner ?? dashboard.OwnerId, body,
            revision: revision, previous: previous);
    }

    private async Task<GetDashboardSnapshotResponse> SnapshotAsync(Dashboard dashboard)
    {
        using var response = await SendAsync(
            HttpMethod.Get, $"/dashboards/{dashboard.Id}/editor-state", dashboard.OwnerId);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<GetDashboardSnapshotResponse>(JsonOptions, Token))!;
    }

    private Task<HttpResponseMessage> SaveWidgetsAsync(
        Dashboard dashboard, long revision, DashboardWidgetUpdateRequest[] widgets) =>
        SendAsync(HttpMethod.Put, $"/dashboards/{dashboard.Id}/widgets", dashboard.OwnerId,
            JsonContent.Create(new UpdateDashboardWidgetsRequest(widgets, revision)));

    private static DashboardWidgetUpdateRequest WidgetUpdate(Widget widget) => new(
        widget.Id, widget.DatasetId, widget.Type, widget.Title, widget.GroupByColumn, widget.MeasureColumn,
        widget.Aggregation.ToString(),
        new WidgetLayoutRequest(widget.Layout.X, widget.Layout.Y, widget.Layout.Width, widget.Layout.Height)
    );

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        Guid owner,
        HttpContent? content = null,
        EntityTagHeaderValue? etag = null,
        long? revision = null,
        Guid? previous = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Add(TestAuthHandler.UserIdHeader, owner.ToString());
        if (etag is not null) request.Headers.IfNoneMatch.Add(etag);
        if (revision.HasValue)
        {
            request.Headers.Add("X-Visual-Revision", revision.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-Previous-Publication-Id", previous?.ToString("D") ?? "none");
        }
        return await fixture.Client.SendAsync(request, Token);
    }

    private static string ThumbnailPath(Dashboard dashboard) => $"/dashboards/{dashboard.Id}/thumbnail";

    private static string Key(Dashboard dashboard, Guid publicationId) =>
        $"dashboard-thumbnails/{dashboard.Id:N}-{publicationId:N}.webp";

    private static byte[] CreateImage(int width = 960, SKEncodedImageFormat format = SKEncodedImageFormat.Webp)
    {
        using var bitmap = new SKBitmap(width, 540);
        bitmap.Erase(SKColors.DarkGreen);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 80);
        return encoded.ToArray();
    }

    private static byte[] Corrupt(byte[] image)
    {
        image.AsSpan(20).Clear();
        return image;
    }

    private static byte[] AsAnimated(byte[] image)
    {
        var result = new byte[image.Length + 14];
        image.CopyTo(result, 0);
        "ANIM"u8.CopyTo(result.AsSpan(image.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(image.Length + 4), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)result.Length - 8);
        return result;
    }

    private sealed class PauseBeforePublication(IOwnerWriteTransactionFactory inner) : IOwnerWriteTransactionFactory
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IOwnerWriteTransaction> BeginAsync(Guid ownerId, CancellationToken cancellationToken)
        {
            Reached.SetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return await inner.BeginAsync(ownerId, cancellationToken);
        }
    }

    private sealed class PublicationCommitFault(bool committed) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            committed ? ValueTask.FromResult(result) : throw new IOException("Commit was interrupted.");

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            committed ? throw new IOException("Commit acknowledgement was lost.") : Task.CompletedTask;
    }
}
