using System.Diagnostics;
using System.Security.Claims;

using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts.Datasets;
using AnalyticDashboard.Application.Analytics.QueryDataset;
using AnalyticDashboard.Application.Common.Pagination;
using AnalyticDashboard.Application.Datasets.DeleteDataset;
using AnalyticDashboard.Application.Datasets.GetDatasetById;
using AnalyticDashboard.Application.Datasets.GetDatasetProfile;
using AnalyticDashboard.Application.Datasets.GetDatasetRows;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Application.Datasets.GetDatasetsSummary;
using AnalyticDashboard.Application.Datasets.GetImportStatus;
using AnalyticDashboard.Application.Datasets.ImportCsvDataset;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.GetDatasetUsage;
using AnalyticDashboard.Application.Datasets.RenameDataset;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Domain.Entities;

using Microsoft.AspNetCore.Mvc;

namespace AnalyticDashboard.Api.Endpoints;

public static class DatasetEndpoints
{
    private const long MaxCsvFileBytes = ImportSessionLimits.MaxCsvFileBytes;

    private const long MaxCsvRequestBytes = ImportSessionLimits.MaxCsvRequestBytes;

    public static IEndpointRouteBuilder MapDatasetEndpoints(
        this IEndpointRouteBuilder app)
    {
        var datasets = app
            .MapGroup("/datasets")
            .WithTags("Datasets")
            .RequireAuthorization()
            .ProducesProblem(
                StatusCodes.Status500InternalServerError
            );

        datasets.MapPost("/import/csv", async (
            IFormFile file,
            HttpRequest request,
            ImportCsvDatasetHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!string.Equals(
                request.Headers["X-Aperture-Request"].ToString(),
                "fetch",
                StringComparison.Ordinal))
            {
                return Results.StatusCode(
                    StatusCodes.Status403Forbidden
                );
            }

            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (file.Length == 0)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["File"] = ["File cannot be empty."]
                    }
                );
            }

            if (file.Length > MaxCsvFileBytes)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status413PayloadTooLarge,
                    title: "CSV file too large",
                    detail: "The CSV file cannot exceed 1 GiB."
                );
            }

            await using var stream = file.OpenReadStream();

            var command = new ImportCsvDatasetCommand(
                ownerId,
                stream,
                file.FileName,
                file.Length
            );

            var result = await handler.HandleAsync(
                command,
                cancellationToken
            );

            return result switch
            {
                ImportCsvDatasetResult.Accepted accepted =>
                    Results.Accepted(
                        value: new ImportCsvDatasetResponse(
                            accepted.DatasetId,
                            accepted.DatasetVersionId,
                            accepted.ImportJobId
                        )
                    ),

                ImportCsvDatasetResult.InvalidFile invalid =>
                    Results.ValidationProblem(
                        new Dictionary<string, string[]>
                        {
                            ["File"] = [invalid.Message]
                        }
                    ),

                _ => throw new UnreachableException()
            };
        })
        .WithName("ImportCsvDataset")
        .DisableAntiforgery()
        .WithMetadata(
            new RequestSizeLimitAttribute(MaxCsvRequestBytes),
            new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxCsvFileBytes }
        )
        .Produces<ImportCsvDatasetResponse>(StatusCodes.Status202Accepted)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        datasets.MapGet("", async (
            GetDatasetsHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken,
            int page = PaginationRequest.DefaultPage,
            int pageSize = PaginationRequest.DefaultPageSize,
            string? search = null,
            bool readyOnly = false,
            [FromQuery(Name = "status")] string[]? statuses = null,
            [FromQuery(Name = "quality")] string[]? quality = null,
            string sort = nameof(DatasetSort.Newest)) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (!TryParseNamedValue(sort, out DatasetSort datasetSort))
            {
                return InvalidListParameter<DatasetSort>("sort");
            }

            if (!TryParseNamedValues(statuses, out DatasetReadiness[] readiness))
            {
                return InvalidListParameter<DatasetReadiness>("status");
            }

            if (!TryParseNamedValues(quality, out DatasetQualityFilter[] qualityFilters))
            {
                return InvalidListParameter<DatasetQualityFilter>("quality");
            }

            var query = new GetDatasetsQuery(
                ownerId,
                new PaginationRequest(page, pageSize),
                search,
                readyOnly,
                readiness,
                qualityFilters,
                datasetSort
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDatasetsResult.Success success =>
                    Results.Ok(
                        new GetDatasetsResponse(
                            success.Data.Items
                                .Select(item =>
                                    new DatasetListItemResponse(
                                        item.Id,
                                        item.Name,
                                        item.CreatedAtUtc,
                                        item.Version is null
                                            ? null
                                            : new DatasetCurrentVersionResponse(
                                                item.Version.Id,
                                                item.Version.VersionNumber,
                                                item.Version.OriginalFileName,
                                                item.Version.RowCount,
                                                item.Version.ColumnCount
                                            ),
                                        "CSV",
                                        "Original",
                                        item.Status,
                                        item.LatestImportStatus,
                                        item.Version?.QualityIssueCount
                                    )
                                )
                                .ToList(),
                            success.Data.Page,
                            success.Data.PageSize,
                            success.Data.TotalCount,
                            success.Data.TotalPages
                        )
                    ),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDatasets")
        .Produces<GetDatasetsResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized);

        datasets.MapGet("/{datasetId:guid}", async (
            Guid datasetId,
            GetDatasetByIdHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var query = new GetDatasetByIdQuery(
                datasetId,
                ownerId
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDatasetByIdResult.Found found =>
                    Results.Ok(
                        new DatasetResponse(
                            found.Id,
                            found.Name,
                            found.CreatedAtUtc,
                            found.LastUpdatedAtUtc,
                            found.Version is null
                                ? null
                                : new DatasetVersionDetailsResponse(
                                    found.Version.Id,
                                    found.Version.VersionNumber,
                                    found.Version.OriginalFileName,
                                    found.Version.RowCount,
                                    found.Version.ColumnCount,
                                    found.Version.SourceFileSizeBytes,
                                    found.Version.ParquetFileSizeBytes
                                )
                        )
                    ),

                GetDatasetByIdResult.NotFound =>
                    Results.NotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDatasetById")
        .Produces<DatasetResponse>()
        .Produces(
            StatusCodes.Status401Unauthorized
        )
        .Produces(
            StatusCodes.Status404NotFound
        );

        datasets.MapPatch("/{datasetId:guid}", async (
            Guid datasetId,
            RenameDatasetRequest request,
            RenameDatasetHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(
                new RenameDatasetCommand(datasetId, ownerId, request.Name),
                cancellationToken
            );

            return result switch
            {
                RenameDatasetResult.Success => Results.NoContent(),
                RenameDatasetResult.NotFound => Results.NotFound(),
                RenameDatasetResult.InvalidName invalid => Results.ValidationProblem(
                    new Dictionary<string, string[]> { ["Name"] = [invalid.Message] }
                ),
                _ => throw new UnreachableException()
            };
        })
        .WithName("RenameDataset")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        datasets.MapGet("/{datasetId:guid}/usage", async (
            Guid datasetId,
            GetDatasetUsageHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(
                new GetDatasetUsageQuery(datasetId, ownerId),
                cancellationToken
            );

            return result switch
            {
                GetDatasetUsageResult.Found found => Results.Ok(found.Dashboards
                    .Select(dashboard => new DatasetUsageDashboardResponse(dashboard.Id, dashboard.Name))
                    .ToList()),
                GetDatasetUsageResult.NotFound => Results.NotFound(),
                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDatasetUsage")
        .Produces<IReadOnlyList<DatasetUsageDashboardResponse>>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        datasets.MapDelete("/{datasetId:guid}", async (
            Guid datasetId,
            DeleteDatasetHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var command = new DeleteDatasetCommand(
                datasetId,
                ownerId
            );

            var result = await handler.HandleAsync(
                command,
                cancellationToken
            );

            return result switch
            {
                DeleteDatasetResult.Success =>
                    Results.NoContent(),

                DeleteDatasetResult.NotFound =>
                    Results.NotFound(),

                DeleteDatasetResult.ImportInProgress =>
                    Results.Problem(
                        statusCode: StatusCodes.Status409Conflict,
                        title: "Dataset import in progress",
                        detail: "The dataset cannot be deleted while an import is pending or running.",
                        extensions: new Dictionary<string, object?>
                        {
                            ["code"] = "dataset_import_in_progress"
                        }
                    ),

                _ => throw new UnreachableException()
            };
        })
        .WithName("DeleteDataset")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        datasets.MapGet("/{datasetId:guid}/import-status", async (
            Guid datasetId,
            GetImportStatusHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var query = new GetImportStatusQuery(
                datasetId,
                ownerId
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetImportStatusResult.Found found =>
                    Results.Ok(
                        new ImportStatusResponse(
                            found.ImportJobId,
                            found.DatasetVersionId,
                            found.Status,
                            found.CreatedAtUtc,
                            found.StartedAtUtc,
                            found.CompletedAtUtc,
                            found.Status == ImportJobStatus.Failed
                                ? "Import failed. Please try again."
                                : null
                        )
                    ),

                GetImportStatusResult.NotFound =>
                    Results.NotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetImportStatus")
        .Produces<ImportStatusResponse>()
        .Produces(
            StatusCodes.Status401Unauthorized
        )
        .Produces(
            StatusCodes.Status404NotFound
        );

        datasets.MapGet("/{datasetId:guid}/profile", async (
            Guid datasetId,
            GetDatasetProfileHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var query = new GetDatasetProfileQuery(
                datasetId,
                ownerId
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDatasetProfileResult.Found found =>
                    Results.Ok(
                        new DatasetProfileResponse(
                            found.Profile.Id,
                            found.Profile.Name,
                            found.Profile.OriginalFileName,
                            found.Profile.RowCount,
                            found.Profile.ColumnCount,
                            found.Profile.Columns
                                .Select(column =>
                                    new DatasetColumnProfileResponse(
                                        column.Name,
                                        column.Type,
                                        column.NullCount,
                                        column.Min,
                                        column.Max,
                                        column.Avg
                                    )
                                )
                                .ToList(),
                            found.Profile.PreviewRows
                        )
                    ),

                GetDatasetProfileResult.NotFound =>
                    Results.NotFound(),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDatasetProfile")
        .Produces<DatasetProfileResponse>()
        .Produces(
            StatusCodes.Status401Unauthorized
        )
        .Produces(
            StatusCodes.Status404NotFound
        );

        datasets.MapGet("/{datasetId:guid}/rows", async (
            Guid datasetId,
            GetDatasetRowsHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken,
            int page = GetDatasetRowsQuery.DefaultPage,
            int pageSize = GetDatasetRowsQuery.DefaultPageSize) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var query = new GetDatasetRowsQuery(
                datasetId,
                ownerId,
                page,
                pageSize
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDatasetRowsResult.Success success =>
                    Results.Ok(
                        new DatasetRowsResponse(
                            success.Items,
                            success.Page,
                            success.PageSize,
                            success.TotalRows,
                            success.TotalPages
                        )
                    ),

                GetDatasetRowsResult.NotFound =>
                    Results.NotFound(),

                GetDatasetRowsResult.InvalidPageSize invalid =>
                    Results.ValidationProblem(
                        new Dictionary<string, string[]>
                        {
                            ["PageSize"] = [invalid.Message]
                        }
                    ),

                _ => throw new UnreachableException()
            };
        })
        .WithName("GetDatasetRows")
        .Produces<DatasetRowsResponse>()
        .ProducesValidationProblem()
        .Produces(
            StatusCodes.Status401Unauthorized
        )
        .Produces(
            StatusCodes.Status404NotFound
        );

        datasets.MapPost("/{datasetId:guid}/query", async (
            Guid datasetId,
            QueryDatasetRequest request,
            QueryDatasetHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            if (!Enum.TryParse<AggregationType>(
                request.Aggregation,
                ignoreCase: true,
                out var aggregation)
                || !Enum.IsDefined(aggregation))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["Aggregation"] =
                        [
                            "Aggregation must be one of: Sum, Average, Min, Max, Count."
                        ]
                    }
                );
            }

            var query = new QueryDatasetQuery(
                datasetId,
                ownerId,
                request.GroupByColumn,
                request.MeasureColumn,
                aggregation
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                QueryDatasetResult.Success success =>
                    Results.Ok(
                        new QueryDatasetResponse(
                            success.Items
                                .Select(item =>
                                    new QueryDatasetItemResponse(
                                        item.Label,
                                        item.Value
                                    )
                                )
                                .ToList()
                        )
                    ),

                QueryDatasetResult.NotFound =>
                    Results.NotFound(),

                QueryDatasetResult.InvalidQuery invalid =>
                    Results.ValidationProblem(
                        new Dictionary<string, string[]>
                        {
                            ["Query"] = [invalid.Message]
                        }
                    ),

                _ => throw new UnreachableException()
            };
        })
        .WithName("QueryDataset")
        .Produces<QueryDatasetResponse>()
        .ProducesValidationProblem()
        .Produces(
            StatusCodes.Status401Unauthorized
        )
        .Produces(
            StatusCodes.Status404NotFound
        );

        datasets.MapGet("/summary", async (
            GetDatasetsSummaryHandler handler,
            ClaimsPrincipal user,
            CancellationToken cancellationToken) =>
        {
            if (!user.TryGetUserId(out var ownerId))
            {
                return Results.Unauthorized();
            }

            var query = new GetDatasetsSummaryQuery(
                ownerId
            );

            var result = await handler.HandleAsync(
                query,
                cancellationToken
            );

            return result switch
            {
                GetDatasetsSummaryResult.Success success =>
                    Results.Ok(new GetDatasetsSummaryResponse(
                        success.TotalCount,
                        success.ReadyCount,
                        success.TotalRows
                    )),

                _ => Results.Problem()
            };
        })
        .WithName("GetDatasetsSummary")
        .Produces<GetDatasetsSummaryResponse>()
        .Produces(StatusCodes.Status401Unauthorized);

        return app;
    }

    private static IResult InvalidListParameter<TEnum>(string parameter)
        where TEnum : struct, Enum =>
        Results.ValidationProblem(new Dictionary<string, string[]>
        {
            [parameter] = [$"Allowed values: {string.Join(", ", Enum.GetNames<TEnum>())}."]
        });

    private static bool TryParseNamedValues<TEnum>(string[]? values, out TEnum[] result)
        where TEnum : struct, Enum
    {
        values ??= [];
        result = new TEnum[values.Length];

        for (var index = 0; index < values.Length; index++)
        {
            if (!TryParseNamedValue(values[index], out result[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseNamedValue<TEnum>(string value, out TEnum result)
        where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out result)
        && string.Equals(value, Enum.GetName(result), StringComparison.OrdinalIgnoreCase);
}
