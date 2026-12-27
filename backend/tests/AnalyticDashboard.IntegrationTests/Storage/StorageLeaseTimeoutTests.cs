using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;
using AnalyticDashboard.IntegrationTests.Concurrency;
using AnalyticDashboard.IntegrationTests.Import;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyticDashboard.IntegrationTests.Storage;

[Collection<ImportPreviewAndValidationCollection>]
public sealed class StorageLeaseTimeoutTests(ApiFixture fixture) : IClassFixture<ApiFixture>, IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ap-lease-");
    private readonly ImportLeaseTests.PulseTimeProvider _clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Workspace_ShouldDistinguishCancellationFromLeaseDeadline(bool cancel)
    {
        var storage = new LocalFileStorage(_root.FullName) { LeaseClock = _clock };
        var leases = Directory.CreateDirectory(Path.Combine(_root.FullName, ".aperture-storage", "staging", "leases"));
        var held = "0123456789abcdef".Select(c => File.Open(Path.Combine(leases.FullName, c.ToString()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)).ToArray();
        try
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pending = storage.CreateWorkspaceAsync(caller.Token);
            Assert.False(pending.IsCompleted);
            if (cancel)
            {
                await caller.CancelAsync();
            }
            _clock.Pulse();
            if (cancel)
            {
                var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                Assert.Equal(caller.Token, error.CancellationToken);
            }
            else
            {
                await Assert.ThrowsAsync<StorageLeaseTimeoutException>(() => pending);
            }
        }
        finally
        {
            foreach (var handle in held) handle.Dispose();
        }
    }

    [Fact]
    public async Task ReadDeadline_ShouldMapToBusyAndServiceUnavailable()
    {
        var storage = new LocalFileStorage(_root.FullName) { LeaseClock = _clock };
        var dataset = Guid.NewGuid().ToString("N");
        var key = $"datasets/{dataset}/source.csv";
        await storage.SaveAsync(key, new MemoryStream("Id\n1\n"u8.ToArray()), Ct);
        using var guard = File.Open(Path.Combine(_root.FullName, ".aperture-storage", "namespaces", dataset),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await using var scope = fixture.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var preview = ActivatorUtilities.CreateInstance<DuckDbCsvPreviewReader>(services, storage);
        var pendingPreview = preview.ReadAsync(key, null, null, Ct);
        _clock.Pulse();
        Assert.Equal(CsvPreviewFailure.Busy, (await Assert.ThrowsAsync<CsvPreviewException>(() => pendingPreview)).Failure);

        var validator = ActivatorUtilities.CreateInstance<DuckDbCsvImportValidator>(services, storage);
        var plan = new DelimitedTextImportPlan(new(',', CsvFileEncoding.Utf8, true, '"', '"', false),
            [new("Id", "INTEGER")]);
        var validation = validator.ValidateAsync(key, plan, Ct);
        _clock.Pulse();
        Assert.Equal(CsvPreviewFailure.Busy, (await Assert.ThrowsAsync<CsvPreviewException>(() => validation)).Failure);

        var xlsx = ActivatorUtilities.CreateInstance<XlsxImportSessionReader>(services, storage);
        var metadata = xlsx.ReadMetadataAsync(key, Ct);
        _clock.Pulse();
        Assert.Equal(XlsxPreviewFailure.Timeout, (await Assert.ThrowsAsync<XlsxPreviewException>(() => metadata)).Failure);

        var read = new DuckDbParquetExecutor(storage).ExecuteAsync(key, (_, _, _) => Task.FromResult(true), Ct);
        _clock.Pulse();
        var timeout = await Assert.ThrowsAsync<StorageLeaseTimeoutException>(() => read);
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        var handler = services.GetRequiredService<IExceptionHandler>();
        Assert.True(await handler.TryHandleAsync(context, timeout, Ct));
        Assert.Equal(503, context.Response.StatusCode);
        Assert.False(await handler.TryHandleAsync(context, new InvalidDataException(), Ct));
    }
}
