using System.Security.Claims;

using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.AspNetCore.Mvc;

namespace AnalyticDashboard.Api.Endpoints;

internal static class ImportAnalysisEndpoints
{
    internal static void Map(RouteGroupBuilder sessions)
    {
        var group = sessions.MapGroup("/{sessionId:guid}/analyses/{analysisId:guid}");
        group.MapGet("", Read);
        group.MapGet("/groups/{code}/records", Read);
        group.MapGet("/records/{row:long}", Read);
        group.MapGet("/records/{row:long}/cells/{column:int}", Read);
        group.MapDelete("", (Guid sessionId, Guid analysisId, HttpContext http, ImportAnalysisRegistry registry) =>
        {
            if (!ImportSessionEndpoints.HasMutationHeader(http.Request))
                return Results.StatusCode(403);
            if (!http.User.TryGetUserId(out var owner))
                return Results.Unauthorized();
            return registry.Cancel(owner, sessionId, analysisId) ? Results.NoContent() : Results.NotFound();
        });
    }

    private static async Task<IResult> Read(Guid sessionId, Guid analysisId, HttpContext http,
        IImportSessionRepository sessions, ImportAnalysisRegistry registry, TimeProvider clock,
        string? code, long? row, int? column, int? start, int? count, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.User.TryGetUserId(out var owner))
            return Results.Unauthorized();
        if (start is < 0 || count is < 1 or > 100 || row is <= 0 || column is <= 0)
            return Results.BadRequest();
        var session = await sessions.GetAccessAsync(sessionId, owner, ct);
        if (session is null || session.ExpiresAtUtc <= clock.GetUtcNow().UtcDateTime)
            return Results.NotFound();
        var result = registry.Read(owner, sessionId, analysisId, session.Revision, code, start ?? 0, count ?? 50,
            row, column, out var status);
        return result is null ? Results.StatusCode(status) : Results.Ok(result);
    }

    // Opt-in on both existing validation contracts, after endpoint binding and before calling the
    // normal validator. A successful response is already a confirmable, fenced validation.
    internal static async ValueTask<object?> Capture(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        if (!http.Request.Query.TryGetValue("analysisId", out var requested))
            return await next(invocation);
        http.Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(requested, out var id) || id == Guid.Empty)
            return Results.BadRequest();
        if (!ImportSessionEndpoints.HasMutationHeader(http.Request))
            return Results.StatusCode(403);
        if (!http.User.TryGetUserId(out var owner))
            return Results.Unauthorized();

        var sessionId = invocation.GetArgument<Guid>(0);
        var body = invocation.Arguments[1]!;
        var revision = body switch
        {
            ImportSessionValidationRequest csv => csv.ExpectedRevision,
            XlsxImportSessionValidationRequest xlsx => xlsx.ExpectedRevision,
            _ => throw new InvalidOperationException()
        };
        if (revision is null or < 0)
            return Results.BadRequest();
        var services = http.RequestServices;
        var ct = http.RequestAborted;
        var session = await services.GetRequiredService<IImportSessionRepository>().GetAccessAsync(sessionId, owner, ct);
        if (session is null || session.ExpiresAtUtc <= services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime)
            return Results.NotFound();
        if (session.Status != ImportSessionStatus.Ready || session.Revision != revision)
            return Results.Conflict();

        var registry = services.GetRequiredService<ImportAnalysisRegistry>();
        var context = services.GetRequiredService<ImportAnalysisContext>();
        var (entry, status) = await registry.BeginAsync(id, owner, sessionId, revision.Value,
            session.ExpiresAtUtc, services.GetRequiredService<LocalFileStorage>(), context, ct);
        if (entry is null)
            return Results.StatusCode(status);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, registry.Cancellation(entry));
        long? validated = null;
        string? failure = "analysis_failed";
        try
        {
            invocation.Arguments[invocation.Arguments.Count - 1] = linked.Token;
            var result = await next(invocation);
            var value = (result as IValueHttpResult)?.Value;
            validated = value switch
            {
                ImportSessionValidationResponse csv => csv.Revision,
                XlsxImportSessionValidationResponse xlsx => xlsx.Revision,
                _ => null
            };
            if (validated.HasValue)
                failure = null;
            else if (value is ProblemDetails problem && problem.Extensions.TryGetValue("code", out var code))
                failure = code is "csv_structural_issues" or "value_validation_failed" or "xlsx_cell_validation_failed"
                    ? null : code?.ToString() ?? "analysis_failed";
            return result;
        }
        catch (DiagnosticIndexStorageException)
        {
            failure = "diagnostic_storage_unavailable";
            return Results.Problem(statusCode: 503, title: "Diagnostic record storage is unavailable",
                extensions: new Dictionary<string, object?> { ["code"] = failure });
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            failure = "cancelled";
            if (ct.IsCancellationRequested)
                throw;
            return Results.Conflict(new { code = "analysis_cancelled" });
        }
        finally
        {
            registry.Finish(entry, validated, failure);
        }
    }
}

