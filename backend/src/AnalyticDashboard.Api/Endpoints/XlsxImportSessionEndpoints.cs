using System.Diagnostics;
using System.Security.Claims;

using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Endpoints;

internal static class XlsxImportSessionEndpoints
{
    public static void Map(RouteGroupBuilder sessions)
    {
        sessions.MapGet("/{sessionId:guid}/xlsx/worksheets", async (
            Guid sessionId,
            HttpContext httpContext,
            ClaimsPrincipal user,
            XlsxImportSessionDiscoveryHandler handler,
            CancellationToken cancellationToken) =>
        {
            httpContext.Response.Headers.CacheControl = "no-store";

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var result = await handler.ReadMetadataAsync(
                sessionId,
                ownerId,
                cancellationToken
            );

            return result switch
            {
                XlsxImportSessionDiscoveryResult<XlsxWorkbookMetadata>.Success success => Results.Ok(
                    new XlsxWorkbookMetadataResponse(
                        success.Revision,
                        success.Value.Worksheets,
                        success.Value.Uses1904DateSystem,
                        success.Value.Worksheets.FirstOrDefault(sheet =>
                            sheet.Visibility == XlsxWorksheetVisibility.Visible)?.Name
                    )
                ),
                XlsxImportSessionDiscoveryResult<XlsxWorkbookMetadata>.NotFound => Results.NotFound(),
                XlsxImportSessionDiscoveryResult<XlsxWorkbookMetadata>.Conflict => ImportSessionEndpoints.SessionConflict(),
                XlsxImportSessionDiscoveryResult<XlsxWorkbookMetadata>.Failed failed => DiscoveryProblem(
                    failed.Failure,
                    failed.Message
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("GetXlsxImportSessionWorksheets")
        .Produces<XlsxWorkbookMetadataResponse>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sessions.MapGet("/{sessionId:guid}/xlsx/range", async (
            Guid sessionId,
            string? sheetName,
            HttpContext httpContext,
            ClaimsPrincipal user,
            XlsxImportSessionDiscoveryHandler handler,
            CancellationToken cancellationToken) =>
        {
            httpContext.Response.Headers.CacheControl = "no-store";

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (string.IsNullOrWhiteSpace(sheetName) || sheetName.Any(char.IsControl))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["SheetName"] = ["A valid worksheet name is required."]
                    }
                );
            }

            var result = await handler.DetectUsedRangeAsync(
                sessionId,
                ownerId,
                sheetName,
                cancellationToken
            );

            return result switch
            {
                XlsxImportSessionDiscoveryResult<XlsxCellRange?>.Success success => Results.Ok(
                    new XlsxWorksheetRangeResponse(
                        success.Revision,
                        sheetName,
                        success.Value,
                        success.Value is { ColumnCount: <= ImportColumnSchema.MaxColumns }
                    )
                ),
                XlsxImportSessionDiscoveryResult<XlsxCellRange?>.NotFound => Results.NotFound(),
                XlsxImportSessionDiscoveryResult<XlsxCellRange?>.Conflict => ImportSessionEndpoints.SessionConflict(),
                XlsxImportSessionDiscoveryResult<XlsxCellRange?>.Failed failed => DiscoveryProblem(
                    failed.Failure,
                    failed.Message
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("GetXlsxImportSessionRange")
        .Produces<XlsxWorksheetRangeResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sessions.MapPost("/{sessionId:guid}/xlsx/preview", async (
            Guid sessionId,
            XlsxImportSessionPreviewRequest body,
            HttpContext httpContext,
            ClaimsPrincipal user,
            XlsxImportSessionPreviewHandler handler,
            CancellationToken cancellationToken) =>
        {
            httpContext.Response.Headers.CacheControl = "no-store";

            if (!ImportSessionEndpoints.HasMutationHeader(httpContext.Request))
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

            XlsxImportConfiguration configuration;

            try
            {
                configuration = body.Configuration?.ToConfiguration()
                    ?? throw new ArgumentException("XLSX configuration is required.");
            }
            catch (ArgumentException)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["Configuration"] =
                        [
                            "Select a worksheet, a valid cell range of at most 512 columns, "
                            + "and whether its first row is a header."
                        ]
                    }
                );
            }

            var result = await handler.HandleAsync(
                sessionId,
                ownerId,
                body.ExpectedRevision.Value,
                configuration,
                body.ColumnNames,
                cancellationToken
            );

            return result switch
            {
                XlsxImportSessionPreviewResult.Success success => Results.Ok(
                    new XlsxImportSessionPreviewResponse(
                        success.Revision,
                        success.Preview.Configuration,
                        success.Preview.SuggestedHasHeader,
                        success.Preview.Header,
                        success.Preview.Columns,
                        success.Preview.Rows,
                        success.Preview.HasTruncatedValues,
                        success.Preview.HasMoreRows
                    )
                ),
                XlsxImportSessionPreviewResult.NotFound => Results.NotFound(),
                XlsxImportSessionPreviewResult.Conflict => ImportSessionEndpoints.SessionConflict(),
                XlsxImportSessionPreviewResult.InvalidColumnNames => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["ColumnNames"] =
                        [
                            "Provide one entry per selected column. Null keeps the suggested name; "
                            + "the final names must be unique and each must contain 1 to 255 valid characters."
                        ]
                    }
                ),
                XlsxImportSessionPreviewResult.Failed failed => DiscoveryProblem(
                    failed.Failure,
                    failed.Message,
                    "XLSX preview unavailable"
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("PreviewXlsxImportSession")
        .Produces<XlsxImportSessionPreviewResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sessions.MapPost("/{sessionId:guid}/xlsx/validate", async (
            Guid sessionId,
            XlsxImportSessionValidationRequest body,
            HttpContext httpContext,
            ClaimsPrincipal user,
            XlsxImportSessionValidationHandler handler,
            CancellationToken cancellationToken) =>
        {
            httpContext.Response.Headers.CacheControl = "no-store";

            if (!ImportSessionEndpoints.HasMutationHeader(httpContext.Request))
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

            XlsxManualCorrection[]? manualCorrections = null;

            if (body.ManualCorrections is { } corrections)
            {
                try
                {
                    if (corrections.Count > XlsxImportPlan.MaxManualCorrections)
                    {
                        throw new ArgumentException("Too many manual corrections.");
                    }

                    manualCorrections = corrections
                        .Select(correction => correction?.ToCorrection()
                            ?? throw new ArgumentException("A correction is required."))
                        .ToArray();
                }
                catch (ArgumentException)
                {
                    return InvalidManualCorrections();
                }
            }

            var result = await handler.HandleAsync(
                sessionId,
                ownerId,
                body.ExpectedRevision.Value,
                body.ColumnTypes,
                manualCorrections,
                cancellationToken,
                body.DateFormats
            );

            return result switch
            {
                XlsxImportSessionValidationResult.Success success => Results.Ok(
                    new XlsxImportSessionValidationResponse(
                        success.Revision,
                        success.Plan,
                        success.Diagnostics
                    )
                ),
                XlsxImportSessionValidationResult.NotFound => Results.NotFound(),
                XlsxImportSessionValidationResult.Conflict => ImportSessionEndpoints.SessionConflict(),
                XlsxImportSessionValidationResult.InvalidTypes => Results.ValidationProblem(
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
                XlsxImportSessionValidationResult.InvalidManualCorrections => InvalidManualCorrections(),
                XlsxImportSessionValidationResult.InvalidCells invalid => Results.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    title: "XLSX cells do not match the selected schema",
                    detail: "No new validation plan was saved. Correct the affected cells or select a suitable column type.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "xlsx_cell_validation_failed",
                        ["revision"] = invalid.Revision,
                        ["columns"] = invalid.Columns,
                        ["diagnostics"] = invalid.Diagnostics
                    }
                ),
                XlsxImportSessionValidationResult.Failed failed => DiscoveryProblem(
                    failed.Failure,
                    failed.Message,
                    "XLSX validation unavailable"
                ),
                _ => throw new UnreachableException()
            };
        })
        .AddEndpointFilter(ImportAnalysisEndpoints.Capture)
        .WithName("ValidateXlsxImportSession")
        .Produces<XlsxImportSessionValidationResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult InvalidManualCorrections()
    {
        return Results.ValidationProblem(
            new Dictionary<string, string[]>
            {
                ["ManualCorrections"] =
                [
                    "Provide up to 1000 unique corrections inside the selected data range, excluding the header. "
                    + "Each replacement must contain at most 32767 valid characters, with at most 1000000 in total."
                ]
            }
        );
    }

    internal static IResult DiscoveryProblem(
        XlsxPreviewFailure failure,
        string message,
        string title = "XLSX discovery unavailable")
    {
        var statusCode = failure switch
        {
            XlsxPreviewFailure.SourceUnavailable => StatusCodes.Status409Conflict,
            XlsxPreviewFailure.Busy => StatusCodes.Status429TooManyRequests,
            XlsxPreviewFailure.Timeout => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status422UnprocessableEntity
        };

        return Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: message,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = failure.ToString()
            }
        );
    }
}
