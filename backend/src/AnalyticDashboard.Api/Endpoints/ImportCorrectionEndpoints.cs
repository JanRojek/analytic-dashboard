using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

namespace AnalyticDashboard.Api.Endpoints;

internal static class ImportCorrectionEndpoints
{
    internal static async Task<IResult> ApplyAsync(Guid sessionId, Guid analysisId,
        StructuredCorrection body, HttpContext http, IImportSessionRepository sessions,
        ImportAnalysisRegistry registry, ImportAnalysisContext context, LocalFileStorage storage,
        DuckDbCsvImportValidator csv, IXlsxImportValidator xlsx, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!ImportSessionEndpoints.HasMutationHeader(http.Request))
            return Results.StatusCode(403);
        if (!http.User.TryGetUserId(out var owner))
            return Results.Unauthorized();
        if (body.NextAnalysisId == Guid.Empty || body.ExpectedRevision < 0 || body.SettingsKey is not { Length: 64 })
            return Results.BadRequest();

        var session = await sessions.GetByIdAndOwnerAsync(sessionId, owner, ct);
        if (session is null || session.IsExpired(clock.GetUtcNow().UtcDateTime))
            return Results.NotFound();
        if (session.Status != ImportSessionStatus.Ready || session.Revision != body.ExpectedRevision)
            return Results.Conflict();

        var (previous, status) = registry.Resolve(owner, sessionId, analysisId, session.Revision, body.SettingsKey);
        if (previous is null)
            return Results.StatusCode(status);

        StructuredEdit? edit;
        try
        {
            edit = registry.PrepareEdit(previous, body, out status);
        }
        catch (ArgumentException exception)
        {
            return Results.Problem(statusCode: 422, title: "Invalid correction", detail: exception.Message);
        }
        if (edit is null)
            return status == 503 ? IndexProblem("diagnostic_index_unreadable") : Results.StatusCode(status);

        ImportAnalysisRegistry.Entry? entry;
        int admission;
        try
        {
            (entry, admission) = await registry.BeginAsync(body.NextAnalysisId, owner, sessionId, session.Revision,
                session.ExpiresAtUtc, storage, context, ct, previous);
        }
        catch (StorageLeaseTimeoutException exception)
        {
            return ImportSessionEndpoints.PreviewProblem(CsvPreviewFailure.Busy, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return IndexProblem("diagnostic_storage_unavailable");
        }
        if (entry is null)
            return admission == 429
                ? ImportSessionEndpoints.PreviewProblem(CsvPreviewFailure.Busy, "All analysis slots are busy.")
                : Results.StatusCode(admission);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, registry.Cancellation(entry));
        var token = linked.Token;
        string? failure = "correction_failed";
        long? saved = null;
        try
        {
            if (body.Undo)
                context.Undo = edit;
            switch (edit.Plan)
            {
                case DelimitedTextImportPlan delimited:
                    await csv.AnalyzeDraftAsync(session.SourceStorageKey, delimited, edit, token);
                    break;
                case XlsxImportPlan workbook:
                    await xlsx.ValidateAsync(session.SourceStorageKey, workbook, token);
                    break;
            }

            token.ThrowIfCancellationRequested();
            var now = clock.GetUtcNow().UtcDateTime;
            if (session.IsExpired(now))
                return Results.NotFound();
            if (context.SourceSha256 != edit.SourceSha256)
                return Results.Conflict(new { code = "source_changed" });

            session.SetPreview(edit.Plan, now);
            await sessions.SaveRevisionAsync(session, body.ExpectedRevision, token);
            saved = session.Revision;
            failure = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            failure = "cancelled";
            ct.ThrowIfCancellationRequested();
            return Results.Conflict(new { code = "analysis_cancelled" });
        }
        catch (OptimisticConcurrencyException)
        {
            return Results.Conflict();
        }
        catch (CsvPreviewException exception)
        {
            failure = exception.Failure.ToString();
            return ImportSessionEndpoints.PreviewProblem(exception.Failure, exception.Message, "Correction unavailable");
        }
        catch (XlsxPreviewException exception)
        {
            failure = exception.Failure.ToString();
            return XlsxImportSessionEndpoints.DiscoveryProblem(exception.Failure, exception.Message, "Correction unavailable");
        }
        catch (DiagnosticIndexStorageException)
        {
            failure = "diagnostic_storage_unavailable";
            return IndexProblem(failure);
        }
        finally
        {
            registry.Finish(entry, null, failure, saved);
        }

        var analysis = registry.Read(owner, sessionId, body.NextAnalysisId, saved!.Value, null, 0, 50, null, null, out _);
        return Results.Ok(new { revision = saved, analysis, before = context.RecoveredBefore ?? edit.Before, after = edit.After });
    }

    private static IResult IndexProblem(string code) =>
        Results.Problem(statusCode: 503, title: "Diagnostic record storage is unavailable",
            extensions: new Dictionary<string, object?> { ["code"] = code });
}

