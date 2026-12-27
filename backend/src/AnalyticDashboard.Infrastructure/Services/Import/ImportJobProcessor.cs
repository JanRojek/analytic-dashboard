using AnalyticDashboard.Application.Datasets.Persistence;

using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class ImportJobProcessor
{
    private readonly IImportJobRepository _importJobRepository;
    private readonly IEnumerable<IImportExecutor> _importExecutors;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ImportJobOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ImportJobProcessor> _logger;
    private readonly IValidatedImportArtifactStore _artifacts;

    public ImportJobProcessor(
        IImportJobRepository importJobRepository,
        IEnumerable<IImportExecutor> importExecutors,
        IServiceScopeFactory scopeFactory,
        IOptions<ImportJobOptions> options,
        TimeProvider timeProvider,
        ILogger<ImportJobProcessor> logger,
        IValidatedImportArtifactStore artifacts)
    {
        _importJobRepository = importJobRepository;
        _importExecutors = importExecutors;
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _artifacts = artifacts;
    }

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var workItem = await _importJobRepository.ClaimNextPendingAsync(
            cancellationToken
        );

        if (workItem is null)
        {
            return false;
        }

        using var logScope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["ImportJobId"] = workItem.Job.Id,
            ["AttemptNumber"] = workItem.AttemptNumber
        });
        var startedAt = _timeProvider.GetTimestamp();
        _logger.LogInformation(
            "Import job {ImportJobId} attempt {AttemptNumber} started.",
            workItem.Job.Id,
            workItem.AttemptNumber
        );

        using var ownershipLost = new CancellationTokenSource();
        using var conversionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var heartbeatCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeat = RunHeartbeatAsync(
            workItem,
            ownershipLost,
            conversionCancellation,
            heartbeatCancellation.Token
        );

        try
        {
            bool processed;
            try
            {
                processed = await ProcessClaimedAsync(
                    workItem,
                    ownershipLost.Token,
                    conversionCancellation.Token,
                    cancellationToken
                );
            }
            finally
            {
                await heartbeatCancellation.CancelAsync();
                await heartbeat;
            }

            if (!processed)
            {
                if (await _importJobRepository.TryAbandonAsync(workItem, cancellationToken))
                {
                    _logger.LogWarning(
                        "Import job {ImportJobId} attempt {AttemptNumber} shortened its lease for recovery after an unexpected failure.",
                        workItem.Job.Id,
                        workItem.AttemptNumber
                    );
                }
                else
                {
                    LogOwnershipLost(workItem);
                }
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Import job {ImportJobId} attempt {AttemptNumber} cancelled because the host is stopping.",
                workItem.Job.Id,
                workItem.AttemptNumber
            );
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Import job {ImportJobId} attempt {AttemptNumber} stopped before its outcome was confirmed. ErrorType {ErrorType}.",
                workItem.Job.Id,
                workItem.AttemptNumber,
                exception.GetType().Name
            );
            throw;
        }
        finally
        {
            _logger.LogInformation(
                "Import job {ImportJobId} attempt {AttemptNumber} finished processing in {ElapsedMilliseconds} ms.",
                workItem.Job.Id,
                workItem.AttemptNumber,
                _timeProvider.GetElapsedTime(startedAt).TotalMilliseconds
            );
        }
    }

    private async Task<bool> ProcessClaimedAsync(
        ImportJobWorkItem workItem,
        CancellationToken ownershipLost,
        CancellationToken conversionToken,
        CancellationToken cancellationToken)
    {
        ImportArtifact importResult;

        try
        {
            var plan = workItem.Job.Plan;
            if (plan?.ValidatedRowCount is null)
            {
                throw new PermanentImportException(
                    "A validated import plan is required. Start a new import session.",
                    new InvalidDataException("Missing validated import plan."),
                    "missing_import_plan"
                );
            }

            var format = workItem.Job.SourceFormat;

            var retained = format.IsDelimitedText() || workItem.Job.RequiresValidatedArtifact
                ? await _artifacts.GetForJobAsync(workItem, conversionToken)
                : null;
            if (workItem.Job.RequiresValidatedArtifact && retained is null)
            {
                throw new InvalidDataException("A validated artifact is required.");
            }

            var executor = _importExecutors.SingleOrDefault(executor => executor.SupportsSourceFormat(format))
                ?? throw new InvalidOperationException($"No import executor registered for format {format}.");

            if (retained is null)
            {
                var resultStorageDirectory =
                    $"datasets/{workItem.Dataset.Id:N}/versions/{workItem.Version.Id:N}/attempts";
                importResult = await Task.Run(
                    () => executor.ImportAsync(workItem.Job.SourceStorageKey, resultStorageDirectory, plan, conversionToken),
                    conversionToken);
            }
            else if (executor is IValidatedArtifactExecutor prepared)
            {
                importResult = await Task.Run(
                    () => prepared.VerifyValidatedArtifactAsync(retained, plan, conversionToken), conversionToken);
            }
            else
            {
                throw new InvalidDataException("The selected executor cannot verify the assigned artifact.");
            }

            conversionToken.ThrowIfCancellationRequested();
        }
        catch (Exception) when (conversionToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogOwnershipLost(workItem);
            return true;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException
            or DirectoryNotFoundException
            or PermanentImportException
            || exception is InvalidDataException && workItem.Job.RequiresValidatedArtifact)
        {
            var failed = await _importJobRepository.TryFailAsync(
                workItem,
                CreateErrorMessage(exception),
                cancellationToken
            );

            if (failed)
            {
                _logger.LogWarning(
                    "Import job {ImportJobId} attempt {AttemptNumber} failed permanently. ErrorType {ErrorType}. DiagnosticCode {DiagnosticCode}.",
                    workItem.Job.Id,
                    workItem.AttemptNumber,
                    (exception is PermanentImportException
                        ? exception.InnerException ?? exception
                        : exception).GetType().Name,
                    (exception as PermanentImportException)?.DiagnosticCode
                );
            }
            else
            {
                LogOwnershipLost(workItem);
            }

            return true;
        }
        catch (StorageLeaseTimeoutException)
        {
            _logger.LogWarning(
                "Import job {ImportJobId} attempt {AttemptNumber} timed out waiting for a storage lease.",
                workItem.Job.Id, workItem.AttemptNumber);
            return false;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Import job {ImportJobId} attempt {AttemptNumber} failed unexpectedly. ErrorType {ErrorType}.",
                workItem.Job.Id,
                workItem.AttemptNumber,
                exception.GetType().Name
            );

            return false;
        }

        if (ownershipLost.IsCancellationRequested)
        {
            LogOwnershipLost(workItem);
            return true;
        }

        try
        {
            var outcome = await _importJobRepository.CompleteAsync(
                workItem,
                importResult,
                cancellationToken
            );
            if (outcome == ImportJobCompletionOutcome.OwnershipLost)
            {
                LogOwnershipLost(workItem);
                return true;
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Import job {ImportJobId} attempt {AttemptNumber} finalization failed; verifying its commit in a fresh scope. ErrorType {ErrorType}.",
                workItem.Job.Id,
                workItem.AttemptNumber,
                exception.GetType().Name
            );

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var verificationScope = _scopeFactory.CreateAsyncScope();
            var repository = verificationScope.ServiceProvider.GetRequiredService<IImportJobRepository>();
            var completed = await repository.IsCompletedAsync(
                workItem,
                importResult,
                deadline.Token
            );
            if (!completed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (exception is InvalidDataException && workItem.Job.RequiresValidatedArtifact)
                {
                    if (!await repository.TryFailAsync(workItem, CreateErrorMessage(exception), cancellationToken))
                    {
                        LogOwnershipLost(workItem);
                    }
                    return true;
                }

                throw;
            }

            _logger.LogWarning(
                "Import job {ImportJobId} attempt {AttemptNumber} completion was confirmed after a database error.",
                workItem.Job.Id,
                workItem.AttemptNumber
            );
        }

        _logger.LogInformation(
            "Import job {ImportJobId} attempt {AttemptNumber} completed with {RowCount} rows and {ColumnCount} columns.",
            workItem.Job.Id,
            workItem.AttemptNumber,
            importResult.RowCount,
            importResult.ColumnCount
        );

        return true;
    }

    private async Task RunHeartbeatAsync(
        ImportJobWorkItem workItem,
        CancellationTokenSource ownershipLost,
        CancellationTokenSource conversionCancellation,
        CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.HeartbeatInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(_options.HeartbeatInterval);
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var repository = scope.ServiceProvider.GetRequiredService<IImportJobRepository>();
                    if (!await repository.TryRenewLeaseAsync(workItem, timeout.Token))
                    {
                        await ownershipLost.CancelAsync();
                        await conversionCancellation.CancelAsync();
                        return;
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(
                        "Import job {ImportJobId} attempt {AttemptNumber} heartbeat failed; ownership is unconfirmed. ErrorType {ErrorType}.",
                        workItem.Job.Id,
                        workItem.AttemptNumber,
                        exception.GetType().Name
                    );
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void LogOwnershipLost(ImportJobWorkItem workItem)
    {
        _logger.LogInformation(
            "Import job {ImportJobId} attempt {AttemptNumber} no longer owns the job; its result was not applied.",
            workItem.Job.Id,
            workItem.AttemptNumber
        );
    }

    private static string CreateErrorMessage(
        Exception exception)
    {
        return exception switch
        {
            FileNotFoundException or DirectoryNotFoundException =>
                "Import source is unavailable.",
            InvalidDataException => "The validated import artifact does not match the approved import.",
            PermanentImportException permanentException
                => permanentException.Message,
            _ => "Import failed."
        };
    }
}
