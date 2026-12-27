using System.Data.Common;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

internal sealed class ImportProbe(string gate) : DbTransactionInterceptor, ILogger<LocalFileStorage>,
    ILogger<StorageCleanupProcessor>
{
    private int _commits;
    private bool _rollbackInjected;

    internal static async Task RunAsync(string root, Guid sessionId, string gate, string operation, CancellationToken token)
    {
        var connection = await Console.In.ReadLineAsync(token) ?? throw new InvalidOperationException();
        var probe = new ImportProbe(gate);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connection,
            ["ImportJobs:WorkerEnabled"] = "false",
            ["StorageCleanup:WorkerEnabled"] = "false",
            ["ImportArtifactRetention:HostBudgetBytes"] = "2048",
            ["ImportArtifactRetention:OwnerBudgetBytes"] = "2048"
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<ILogger<StorageCleanupProcessor>>(probe);
        services.AddDbContext<AppDbContext>(options => options.AddInterceptors(probe));
        services.AddInfrastructure(configuration);
        services.AddSingleton(new LocalFileStorage(root, probe));
        services.AddScoped<ImportSessionValidationHandler>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var session = await db.ImportSessions.AsNoTracking().SingleAsync(item => item.Id == sessionId, token);
        probe.Pause("start");

        switch (operation)
        {
            case "validate":
                var result = await sp.GetRequiredService<ImportSessionValidationHandler>().HandleAsync(
                    session.Id, session.OwnerId, session.Revision, null, null, null, null, token);
                Console.WriteLine(result.GetType().Name);
                break;
            case "reserve":
                var reservation = await sp.GetRequiredService<IValidatedImportArtifactStore>().ReserveAsync(
                    session.OwnerId, session.Id, session.Revision, 1024, DateTime.UtcNow.AddMinutes(2), token);
                Console.WriteLine(reservation is null ? "denied" : "reserved");
                break;
            case "confirm":
                var confirmation = await sp.GetRequiredService<IImportSessionConfirmationStore>().ConfirmAsync(
                    session.Id, session.OwnerId, session.Revision, "Data", token);
                Console.WriteLine(confirmation.GetType().Name);
                break;
            case "cancel":
                var cancellation = await sp.GetRequiredService<IImportSessionLifecycleStore>().CancelAsync(
                    session.Id, session.OwnerId, token);
                Console.WriteLine(cancellation.GetType().Name);
                break;
            case "expire":
                Console.WriteLine(await sp.GetRequiredService<IImportSessionLifecycleStore>().ExpireNextAsync(token));
                break;
            case "worker":
                Console.WriteLine(await sp.GetRequiredService<ImportJobProcessor>().ProcessNextAsync(token));
                break;
            case "cleanup":
                Console.WriteLine(await sp.GetRequiredService<StorageCleanupProcessor>().ProcessNextAsync(token));
                break;
            case "delete":
                Console.WriteLine(await sp.GetRequiredService<IDatasetDeletionStore>().DeleteAsync(
                    session.DatasetId, session.OwnerId, token));
                break;
            default:
                throw new ArgumentException("Unknown import probe operation.");
        }
    }

    private void Pause(string point)
    {
        if (gate != point)
        {
            return;
        }
        Console.WriteLine("paused");
        if (Console.ReadLine() != "continue")
        {
            throw new InvalidOperationException("The import probe lost its barrier.");
        }
    }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (_commits == 1 && gate == "rollback" && !_rollbackInjected)
        {
            _rollbackInjected = true;
            throw new IOException("Injected failure before COMMIT.");
        }
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default)
    {
        if (_commits == 2 && gate == "unavailable")
        {
            throw new IOException("Injected unavailable outcome verification.");
        }

        return ValueTask.FromResult(result);
    }

    public override Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (++_commits == 2)
        {
            Pause("committed");
            Pause("superseded");
            if (gate is "lost-ack" or "unavailable" or "superseded")
            {
                throw new IOException("Injected lost COMMIT acknowledgement.");
            }
        }
        return Task.CompletedTask;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        if (message.EndsWith("opened.", StringComparison.Ordinal)) Pause("staging");
        if (message.EndsWith("file installation completed.", StringComparison.Ordinal)) Pause("installed");
        if (message.StartsWith("Local storage paired read lease", StringComparison.Ordinal)) Pause("reading");
        if (message.EndsWith("files removed.", StringComparison.Ordinal)) Pause("removed");
        if (message.StartsWith("Releasing import workspace", StringComparison.Ordinal)) Pause("workspace");
    }
}
