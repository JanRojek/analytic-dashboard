using System.Text;
using System.Security.Cryptography;

using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Storage;

using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DuckDbCsvImportValidator : ICsvImportValidator
{
    private static readonly SemaphoreSlim Slots = new(1, 1);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private readonly LocalFileStorage _fileStorage;
    private readonly DuckDbCsvImporter _importer;
    private readonly ILogger<DuckDbCsvImportValidator> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ImportAnalysisContext? _analysis;

    public DuckDbCsvImportValidator(
        LocalFileStorage fileStorage,
        DuckDbCsvImporter importer,
        ILogger<DuckDbCsvImportValidator> logger,
        IServiceScopeFactory scopeFactory,
        TimeProvider? timeProvider = null,
        ImportAnalysisContext? analysis = null)
    {
        _analysis = analysis;
        _fileStorage = fileStorage;
        _importer = importer;
        _logger = logger;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<CsvValidationSummary> ValidateSessionAsync(
        ImportSession session,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken) =>
        (await ValidateAsync(session.SourceStorageKey, plan, session, cancellationToken))!;

    public async Task<CsvValidationSummary> ValidateAsync(
        string sourceStorageKey,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken) =>
        (await ValidateAsync(sourceStorageKey, plan, null, cancellationToken))!;

    public async Task AnalyzeDraftAsync(string sourceStorageKey, DelimitedTextImportPlan plan,
        StructuredEdit edit, CancellationToken cancellationToken)
    {
        if (_analysis?.Index is null)
        {
            throw new InvalidOperationException("A diagnostic index is required.");
        }

        try
        {
            await ValidateAsync(sourceStorageKey, plan, null, cancellationToken, edit);
        }
        catch (CsvStructuralValidationException)
        {
            // The diagnostic pass has recorded the certified prefix and any unresolved issues.
        }
    }

    private async Task<CsvValidationSummary?> ValidateAsync(
        string sourceStorageKey,
        DelimitedTextImportPlan plan,
        ImportSession? session,
        CancellationToken cancellationToken,
        StructuredEdit? edit = null)
    {
        if (!ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The import plan contains unsupported column types."
            );
        }

        if (!await Slots.WaitAsync(0, cancellationToken))
        {
            throw new CsvPreviewException(CsvPreviewFailure.Busy, "Import validation is busy.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            _analysis?.Index?.Bind(plan);
            using var workspace = await _fileStorage.CreateWorkspaceAsync(timeout.Token);
            if (edit is not null && plan.ManualCorrections.Any(c => c.RecordNumber == edit.Row && !c.Skip))
            {
                await _importer.VerifyRecordAsync(plan, edit, workspace.Directory.FullName, timeout.Token);
            }
            var summary = await _fileStorage.ExecuteWithReadLeaseAsync(
                sourceStorageKey,
                (path, ct) => Task.Run(() => ValidateCoreAsync(path, workspace.Directory, plan, ct, edit is not null), ct),
                timeout.Token
            );
            if (session is null || summary is null)
            {
                return summary;
            }

            // InstallAsync takes an exclusive namespace lock, after the read lease is released.
            return await RetainAsync(session, plan, summary, workspace, timeout.Token);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.Timeout,
                "Import validation exceeded its execution time limit."
            );
        }
        catch (DuckDBException exception) when (edit is not null)
        {
            if (DuckDbCsvRecordLimit.IsExceeded(exception))
                throw DuckDbCsvRecordLimit.CreateException();

            if (exception.ErrorType is DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion
                or DuckDBErrorType.Parser)
                throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv,
                    "The edited record is incompatible with the selected dialect.");

            _logger.LogWarning("Correction verification unavailable. ErrorType {ErrorType}.", exception.ErrorType);
            throw new CsvPreviewException(CsvPreviewFailure.Busy, "Correction verification is unavailable.");
        }
        catch (StorageLeaseTimeoutException exception)
        {
            throw new CsvPreviewException(CsvPreviewFailure.Busy, exception.Message);
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or DirectoryNotFoundException or StorageNamespaceClosedException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.SourceUnavailable,
                "The import source is no longer available."
            );
        }
        catch (DecoderFallbackException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The file cannot be decoded using the selected encoding."
            );
        }
        finally
        {
            Slots.Release();
        }
    }

    private async Task<CsvValidationSummary?> ValidateCoreAsync(
        string sourcePath,
        DirectoryInfo workspace,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken,
        bool draft)
    {
        try
        {
            await CsvSourceEncoding.VerifyCorrectionSourceAsync(sourcePath, plan, cancellationToken);
            var utf8Path = await CsvSourceEncoding.PrepareUtf8Async(
                sourcePath,
                workspace.FullName,
                plan.Configuration,
                cancellationToken
            );

            var working = utf8Path;

            async Task DiagnoseAsync(ImportDiagnosticIndex index)
            {
                index.SourceSha256 = plan.CorrectionSourceSha256
                    ?? await CsvSourceEncoding.HashSourceAsync(sourcePath, cancellationToken);
                await _importer.DiagnoseAsync(working.Path, workspace.FullName, plan, index, cancellationToken, _analysis);
            }
            CsvPreparedSource prepared;
            try
            {
                prepared = await CsvRepairProcessor.PrepareAsync(utf8Path, workspace.FullName, plan,
                    cancellationToken, onWorkingSource: _analysis?.Index is null ? null : source => working = source);
            }
            catch (CsvStructuralValidationException) when (_analysis?.Index is { } index)
            {
                await DiagnoseAsync(index);
                throw;
            }

            if (draft)
            {
                await DiagnoseAsync(_analysis!.Index!);
                return null;
            }

            var contentSha256 = await prepared.ComputeContentSha256Async(
                cancellationToken
            );

            try
            {
                await _importer.ConvertToParquetAsync(
                    prepared.Path,
                    Path.Combine(workspace.FullName, "validation.parquet"),
                    plan,
                    prepared.Terminator,
                    prepared.ExpectedRowCount,
                    cancellationToken,
                    prepared.RepairSummary.HasChanges || plan.Configuration.SkipLeadingLines > 0
                );
            }
            catch (DelimitedValueValidationException exception)
            {
                if (_analysis?.Index is { } index)
                {
                    await DiagnoseAsync(index);
                    if (index.Groups().Sum(group => group.Occurrences) != exception.Diagnostics.IssueCount)
                    {
                        throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv,
                            "The diagnostic record map does not agree with the validated values.");
                    }
                }
                exception.Structure = prepared.Diagnostics;
                throw;
            }
            catch (DuckDBException exception) when (exception.ErrorType is
                DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion)
            {
                _logger.LogInformation(
                    "Delimited text validation failed. ErrorType {ErrorType}.",
                    exception.ErrorType
                );

                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The data does not match the selected schema or column types. Try adjusting the settings or importing the affected columns as text.",
                    prepared.Diagnostics
                );
            }
            catch (InvalidDataException)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The Parquet result does not match the validated schema and row count."
                );
            }

            if (_analysis?.Index is { } complete)
            {
                complete.LastCertifiedRow = prepared.Diagnostics.CompletedRecordCount;
                if (plan.ManualCorrections.Count > 0)
                    complete.SourceSha256 = plan.CorrectionSourceSha256
                        ?? await CsvSourceEncoding.HashSourceAsync(sourcePath, cancellationToken);
            }

            return new CsvValidationSummary(
                checked((int)prepared.ExpectedRowCount),
                prepared.RepairSummary,
                prepared.Diagnostics,
                contentSha256
            );
        }
        catch (DuckDBException exception) when (_analysis?.Index is not null && DuckDbCsvRecordLimit.IsExceeded(exception))
        {
            throw DuckDbCsvRecordLimit.CreateException();
        }
        catch (DuckDBException exception) when (_analysis?.Index is not null
            && exception.ErrorType is DuckDBErrorType.InvalidInput or DuckDBErrorType.Conversion)
        {
            throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv,
                "The delimited values could not be read with the selected dialect.");
        }
        catch (DecoderFallbackException) when (plan.Configuration.Encoding == CsvFileEncoding.Utf8)
        {
            // Locate the invalid byte only on failure, without an extra pass for valid imports.
            await CsvSourceEncoding.DetectAsync(sourcePath, cancellationToken, requireUtf8: true);
            throw;
        }
    }

    private async Task<CsvValidationSummary> RetainAsync(
        ImportSession session,
        DelimitedTextImportPlan plan,
        CsvValidationSummary summary,
        LocalFileStorage.Workspace workspace,
        CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var expires = now.Add(Timeout);
        var path = Path.Combine(workspace.Directory.FullName, "validation.parquet");
        var size = new FileInfo(path).Length;
        var reservation = await store.ReserveAsync(session.OwnerId, session.Id, session.Revision, size,
            expires < session.ExpiresAtUtc ? expires : session.ExpiresAtUtc, cancellationToken, workspace.Id);
        if (reservation is null)
        {
            _logger.LogInformation("Retention budget unavailable for session {SessionId}.", session.Id);
            return summary;
        }

        var validated = plan.WithValidation(summary.RowCount, summary.RepairSummary, summary.ContentSha256);
        string? stagedDigest = null;
        try
        {
            var result = await StageVerifiedAsync(path, store, reservation, cancellationToken);
            await using var staged = result.File;
            // Ready is charged once. Do not promote until the original has actually gone.
            File.Delete(path);
            stagedDigest = result.Digest;
            var revision = await store.CompleteValidationAsync(session.OwnerId, session.Id, reservation.Id,
                validated, size, stagedDigest, ct => _fileStorage.InstallAsync(staged, reservation.StorageKey, ct),
                cancellationToken);
            return summary with { RetainedRevision = revision };
        }
        catch
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var recovery = _scopeFactory.CreateAsyncScope();
            var fresh = recovery.ServiceProvider.GetRequiredService<IValidatedImportArtifactStore>();
            if (stagedDigest is not null)
            {
                var committed = await fresh.ResolveValidationAsync(reservation, validated, stagedDigest, deadline.Token);
                if (committed is { } revision)
                {
                    return summary with { RetainedRevision = revision };
                }
            }
            else
            {
                await fresh.TryRetireReservationAsync(session.OwnerId, reservation.Id, deadline.Token);
            }
            throw;
        }
    }

    private async Task<(LocalStagedFile File, string Digest)> StageVerifiedAsync(
        string path,
        IValidatedImportArtifactStore store,
        ValidatedImportArtifact reservation,
        CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
        file.Position = 0;
        var staged = await _fileStorage.StageAsync(file, reservation.Id, async ct =>
        {
            if (!await store.IsReservedAsync(reservation.OwnerId, reservation.Id, ct))
            {
                throw new OptimisticConcurrencyException("The reservation is no longer active.",
                    new InvalidOperationException());
            }
        }, cancellationToken);
        try
        {
            await using var copy = File.OpenRead(staged.Path);
            if (copy.Length != reservation.SizeBytes
                || Convert.ToHexString(await SHA256.HashDataAsync(copy, cancellationToken)) != digest)
            {
                throw new InvalidDataException("Staged Parquet does not match the validation output.");
            }
            return (staged, digest);
        }
        catch
        {
            await staged.DisposeAsync();
            throw;
        }
    }
}
