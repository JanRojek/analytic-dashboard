using System.Diagnostics;
using System.Security.Claims;

using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

using Microsoft.AspNetCore.Mvc;

namespace AnalyticDashboard.Api.Endpoints;

public static class ImportSessionEndpoints
{
    public static IEndpointRouteBuilder MapImportSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var sessions = app
            .MapGroup("/datasets/import-sessions")
            .WithTags("Import sessions")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        MapUploadEndpoint(sessions, "/csv", "CreateCsvImportSession", ImportSourceFormat.Csv);
        MapUploadEndpoint(sessions, "/tsv", "CreateTsvImportSession", ImportSourceFormat.Tsv);
        MapUploadEndpoint(sessions, "/xlsx", "CreateXlsxImportSession", ImportSourceFormat.Xlsx);

        XlsxImportSessionEndpoints.Map(sessions);
        ImportAnalysisEndpoints.Map(sessions);

        sessions.MapGet("/{sessionId:guid}", async (
            Guid sessionId,
            ClaimsPrincipal user,
            ImportSessionService service,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var result = await service.GetAsync(
                sessionId,
                ownerId,
                cancellationToken
            );

            return result switch
            {
                GetImportSessionResult.Found found =>
                    Results.Ok(ImportSessionResponse.FromSession(found.Session)),

                GetImportSessionResult.NotFound => Results.NotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetImportSession")
        .Produces<ImportSessionResponse>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        sessions.MapDelete("/{sessionId:guid}", async (
            Guid sessionId,
            HttpRequest request,
            ClaimsPrincipal user,
            ImportSessionService service,
            ImportAnalysisRegistry analyses,
            CancellationToken cancellationToken) =>
        {
            if (!HasMutationHeader(request))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var result = await service.CancelAsync(
                sessionId,
                ownerId,
                cancellationToken
            );

            if (result is CancelImportSessionResult.Cancelled)
            {
                analyses.CancelSession(ownerId, sessionId);
            }

            return result switch
            {
                CancelImportSessionResult.Cancelled => Results.NoContent(),
                CancelImportSessionResult.NotFound => Results.NotFound(),
                CancelImportSessionResult.AlreadyConfirmed => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Import session has already been confirmed"
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("CancelImportSession")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        sessions.MapGet("/{sessionId:guid}/raw-preview", async (
            Guid sessionId,
            CsvFileEncoding? encoding,
            long? offset,
            int? skipLeadingLines,
            HttpContext httpContext,
            ClaimsPrincipal user,
            GetImportSessionRawPreviewHandler handler,
            CancellationToken cancellationToken) =>
        {
            httpContext.Response.Headers.CacheControl = "no-store";

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (encoding is not null && !Enum.IsDefined(encoding.Value))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["Encoding"] = ["Unsupported text encoding."]
                    }
                );
            }

            if (offset is < 0 || skipLeadingLines is < 0 or > DelimitedTextImportConfiguration.MaxSkipLeadingLines)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["Offset"] = ["Invalid raw preview offset or leading line count."]
                    }
                );
            }

            var query = new GetImportSessionRawPreviewQuery(
                sessionId,
                ownerId,
                encoding,
                offset ?? 0,
                skipLeadingLines ?? 0
            );

            var result = await handler.HandleAsync(query, cancellationToken);

            return result switch
            {
                GetImportSessionRawPreviewResult.Success success => Results.Ok(
                    new ImportSessionRawPreviewResponse(
                        success.Revision,
                        success.Preview.Encoding,
                        success.Preview.Text,
                        success.Preview.IsTruncated,
                        success.Preview.EncodingWasInferred,
                        success.Preview.Offset,
                        success.Preview.SkipLeadingLines
                    )
                ),
                GetImportSessionRawPreviewResult.NotFound => Results.NotFound(),
                GetImportSessionRawPreviewResult.Conflict => SessionConflict(),
                GetImportSessionRawPreviewResult.Failed failed => PreviewProblem(
                    failed.Failure,
                    failed.Message,
                    "Raw import preview unavailable",
                    alternatives: failed.Alternatives
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("GetImportSessionRawPreview")
        .Produces<ImportSessionRawPreviewResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sessions.MapPost("/{sessionId:guid}/preview", async (
            Guid sessionId,
            ImportSessionPreviewRequest body,
            HttpRequest request,
            ClaimsPrincipal user,
            ImportSessionPreviewHandler handler,
            CancellationToken cancellationToken) =>
        {
            if (!HasMutationHeader(request))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (body.ExpectedRevision is null or < 0)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["ExpectedRevision"] = ["A non-negative revision is required."]
                    }
                );
            }

            if (body.Encoding is { } encoding && (body.Configuration is not null || !Enum.IsDefined(encoding)))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Encoding"] = ["Select one supported encoding without a full configuration."]
                });
            }

            if (body.ColumnNames is not null && (body.Configuration is null
                || body.ColumnNames.Count is < 1 or > 512
                || body.ColumnNames.Any(name => name is not null
                    && (name.Length > 255 || name.Any(char.IsControl)))))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["ColumnNames"] = ["Provide a complete delimited text configuration and 1 to 512 column names, each up to 255 characters without control characters."]
                    }
                );
            }

            DelimitedTextImportConfiguration? configuration;

            try
            {
                configuration = body.Configuration?.ToConfiguration();
            }
            catch (ArgumentException exception) when (exception.ParamName == "delimiter")
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Configuration.Delimiter"] =
                    [
                        "Choose no delimiter, or use one character other than a control character. "
                        + "Tab is allowed. The delimiter must differ from quote and escape."
                    ]
                });
            }
            catch (ArgumentException)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["Configuration"] = ["Invalid or incomplete delimited text configuration."]
                    }
                );
            }

            if (configuration is { Delimiter: null } && body.ColumnNames is { Count: > 1 })
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ColumnNames"] = ["Use one column name when no delimiter is selected."]
                });
            }

            var result = await handler.HandleAsync(
                sessionId,
                ownerId,
                body.ExpectedRevision.Value,
                configuration,
                body.ColumnNames,
                cancellationToken,
                body.Encoding
            );

            return result switch
            {
                ImportSessionPreviewResult.Success success => Results.Ok(
                    new ImportSessionPreviewResponse(
                        success.Revision,
                        success.Preview.Configuration,
                        success.Preview.Columns.Select(column => new CsvPreviewColumnResponse(
                            column.Name,
                            column.SuggestedType,
                            column.ImportType,
                            column.NumericPrecisionRisk
                        )).ToArray(),
                        success.Preview.Rows,
                        success.Preview.HasTruncatedValues,
                        success.Preview.EncodingWasInferred,
                        success.Preview.IsSchemaOnly
                    )
                ),
                ImportSessionPreviewResult.NotFound => Results.NotFound(),
                ImportSessionPreviewResult.Conflict => Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Import session state or revision changed",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "import_session_conflict"
                    }
                ),
                ImportSessionPreviewResult.Failed failed => PreviewProblem(
                    failed.Failure,
                    failed.Message,
                    alternatives: failed.Alternatives
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("PreviewDelimitedTextImportSession")
        .Produces<ImportSessionPreviewResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sessions.MapPost("/{sessionId:guid}/validate", async (
            Guid sessionId,
            ImportSessionValidationRequest body,
            HttpRequest request,
            ClaimsPrincipal user,
            ImportSessionValidationHandler handler,
            CancellationToken cancellationToken) =>
        {
            if (!HasMutationHeader(request))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (body.ExpectedRevision is null or < 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ExpectedRevision"] = ["A non-negative revision is required."]
                });
            }

            if (body.ManualCorrections?.Any(correction => correction is null) == true)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ManualCorrections"] = ["Manual corrections cannot contain null entries."]
                });
            }

            if (body.FragmentCorrections?.Any(correction => correction is null
                || correction.Offset is null || correction.OriginalText is null
                || correction.Replacement is null) == true)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["FragmentCorrections"] = ["Each fragment requires an offset, original text and replacement text."]
                });
            }

            var result = await handler.HandleAsync(
                sessionId,
                ownerId,
                body.ExpectedRevision.Value,
                body.ColumnTypes,
                body.RepairOptions,
                body.ManualCorrections?.Select(correction => new CsvManualCorrection(
                    correction!.RecordNumber,
                    correction.Skip,
                    correction.Replacement
                )).ToArray(),
                body.FragmentCorrections?.Select(correction => new CsvFragmentCorrection(
                    correction!.Offset!.Value,
                    correction.OriginalText!,
                    correction.Replacement!
                )).ToArray(),
                cancellationToken,
                body.DateFormats
            );

            return result switch
            {
                ImportSessionValidationResult.Success success => Results.Ok(
                    new ImportSessionValidationResponse(
                        success.Revision,
                        success.Plan,
                        CsvStructuralDiagnosticsResponse.FromDiagnostics(success.Diagnostics)
                    )
                ),
                ImportSessionValidationResult.NotFound => Results.NotFound(),
                ImportSessionValidationResult.Conflict => SessionConflict(),
                ImportSessionValidationResult.InvalidTypes => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["ColumnTypes"] =
                        [
                            body.ColumnTypes?.Any(ImportColumnSchema.IsRetiredType) == true
                                ? "HUGEINT and UHUGEINT cannot be stored exactly in Parquet; use VARCHAR instead."
                                : "Provide a supported import type for every column."
                        ]
                    }
                ),
                ImportSessionValidationResult.InvalidRepairOptions => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["RepairOptions"] = ["Repeated header removal requires a header."]
                    }
                ),
                ImportSessionValidationResult.InvalidManualCorrections => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["ManualCorrections"] = ["Provide unique data record numbers and either a replacement or an explicit skip, within the correction limits."]
                    }
                ),
                ImportSessionValidationResult.InvalidFragmentCorrections => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["FragmentCorrections"] = ["Provide non-overlapping fragment offsets and text within the correction limits."]
                    }
                ),
                ImportSessionValidationResult.ValueFailure failed => Results.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    title: failed.Diagnostics.Issues.Any(issue => ImportColumnSchema.IsTemporalType(issue.TargetType))
                        ? "Values cannot be imported without loss"
                        : "Numeric values cannot be imported without loss",
                    detail: "Choose a compatible type or VARCHAR to keep the original text.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "value_validation_failed",
                        ["revision"] = failed.Revision,
                        ["diagnostics"] = failed.Structure is null
                            ? null : CsvStructuralDiagnosticsResponse.FromDiagnostics(failed.Structure),
                        ["valueDiagnostics"] = failed.Diagnostics
                    }
                ),
                ImportSessionValidationResult.StructuralFailure failed => Results.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    title: "Import structure validation failed",
                    detail: failed.Diagnostics.Issues.Any(issue => issue.IsHeader && issue.Kind == CsvStructuralIssueKind.BlankRecord)
                        ? CsvStructuralIssue.BlankHeaderMessage
                        : "Resolve the reported structural issues before import.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "csv_structural_issues",
                        ["revision"] = failed.Revision,
                        ["diagnostics"] = CsvStructuralDiagnosticsResponse.FromDiagnostics(failed.Diagnostics)
                    }
                ),
                ImportSessionValidationResult.Failed failed => PreviewProblem(
                    failed.Failure,
                    failed.Message,
                    "Import validation failed",
                    failed.Diagnostics,
                    body.ExpectedRevision.Value
                ),
                _ => throw new UnreachableException()
            };
        })
        .AddEndpointFilter(ImportAnalysisEndpoints.Capture)
        .WithName("ValidateDelimitedTextImportSession")
        .Produces<ImportSessionValidationResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sessions.MapPost("/{sessionId:guid}/confirm", async (
            Guid sessionId,
            ConfirmImportSessionRequest body,
            HttpRequest request,
            ClaimsPrincipal user,
            IImportSessionConfirmationStore store,
            CancellationToken cancellationToken) =>
        {
            if (!HasMutationHeader(request))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var name = body.DatasetName?.Trim();

            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)
                || name.EnumerateRunes().Count() > Dataset.MaxNameLength)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["DatasetName"] = [$"Dataset name must contain 1 to {Dataset.MaxNameLength} characters."]
                });
            }

            if (body.ExpectedRevision is null or < 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ExpectedRevision"] = ["A non-negative revision is required."]
                });
            }

            var result = await store.ConfirmAsync(
                sessionId,
                ownerId,
                body.ExpectedRevision.Value,
                name,
                cancellationToken
            );

            return result switch
            {
                ImportSessionConfirmationResult.Accepted accepted => Results.Accepted(
                    value: new ConfirmImportSessionResponse(
                        accepted.DatasetId,
                        accepted.DatasetVersionId,
                        accepted.ImportJobId
                    )
                ),
                ImportSessionConfirmationResult.NotFound => Results.NotFound(),
                ImportSessionConfirmationResult.Conflict => SessionConflict(),
                _ => throw new UnreachableException()
            };
        })
        .WithName("ConfirmImportSession")
        .Produces<ConfirmImportSessionResponse>(StatusCodes.Status202Accepted)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    private static void MapUploadEndpoint(
        RouteGroupBuilder sessions,
        string route,
        string endpointName,
        ImportSourceFormat sourceFormat)
    {
        var limits = ImportSessionLimits.ForFormat(sourceFormat);

        sessions.MapPost(route, (
            IFormFile file,
            HttpRequest request,
            ClaimsPrincipal user,
            ImportSessionService service,
            CancellationToken cancellationToken) =>
            UploadImportSessionAsync(file, sourceFormat, request, user, service, cancellationToken))
            .WithName(endpointName)
            .DisableAntiforgery()
            .WithMetadata(
                new RequestSizeLimitAttribute(limits.RequestBytes),
                new RequestFormLimitsAttribute
                {
                    MultipartBodyLengthLimit = limits.FileBytes
                }
            )
            .Produces<ImportSessionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);
    }

    private static async Task<IResult> UploadImportSessionAsync(
        IFormFile file,
        ImportSourceFormat sourceFormat,
        HttpRequest request,
        ClaimsPrincipal user,
        ImportSessionService service,
        CancellationToken cancellationToken)
    {
        if (!HasMutationHeader(request))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!user.TryGetUserId(out var ownerId))
        {
            return Results.Unauthorized();
        }

        var limits = ImportSessionLimits.ForFormat(sourceFormat);

        if (file.Length > limits.FileBytes)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: "File too large",
                detail: $"The file size cannot exceed {limits.DisplaySize}."
            );
        }

        await using var stream = file.OpenReadStream();

        var result = await service.UploadAsync(
            ownerId,
            sourceFormat,
            stream,
            file.FileName,
            file.Length,
            cancellationToken
        );

        return result switch
        {
            CreateImportSessionResult.Created created => Results.Created(
                $"/datasets/import-sessions/{created.Session.Id}",
                ImportSessionResponse.FromSession(created.Session)
            ),
            CreateImportSessionResult.InvalidFile invalid => Results.ValidationProblem(
                new Dictionary<string, string[]> { ["File"] = [invalid.Message] }
            ),
            CreateImportSessionResult.LimitReached => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Active import session limit reached",
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "import_session_limit_reached"
                }
            ),
            CreateImportSessionResult.SessionUnavailable => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Import session is no longer available"
            ),
            _ => throw new UnreachableException()
        };
    }

    internal static IResult SessionConflict()
    {
        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Import session state or revision changed, or validation is missing",
            extensions: new Dictionary<string, object?>
            {
                ["code"] = "import_session_conflict"
            }
        );
    }

    internal static IResult PreviewProblem(
        CsvPreviewFailure failure,
        string message,
        string title = "Import preview unavailable",
        CsvStructuralDiagnostics? diagnostics = null,
        long? revision = null,
        IReadOnlyList<CsvPreviewAlternative>? alternatives = null)
    {
        var statusCode = failure switch
        {
            CsvPreviewFailure.Busy => StatusCodes.Status429TooManyRequests,
            CsvPreviewFailure.Timeout => StatusCodes.Status503ServiceUnavailable,
            CsvPreviewFailure.SourceUnavailable => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status422UnprocessableEntity
        };

        var extensions = new Dictionary<string, object?>
        {
            ["code"] = failure.ToString()
        };

        if (alternatives is not null)
        {
            extensions["alternatives"] = alternatives;
        }

        if (diagnostics is not null)
        {
            extensions["revision"] = revision;
            extensions["diagnostics"] = CsvStructuralDiagnosticsResponse.FromDiagnostics(diagnostics);
        }

        return Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: message,
            extensions: extensions
        );
    }

    internal static bool HasMutationHeader(HttpRequest request)
    {
        return string.Equals(
            request.Headers["X-Aperture-Request"].ToString(),
            "fetch",
            StringComparison.Ordinal
        );
    }
}
