namespace AnalyticDashboard.Application.Common.Pagination;

public sealed record ResolvedPagination(
    int Page,
    int PageSize,
    int Skip,
    int TotalPages
);
