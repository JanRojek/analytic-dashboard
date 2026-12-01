using AnalyticDashboard.Application.Common.Pagination;

namespace AnalyticDashboard.Application.Projects.GetProjects;

public abstract record GetProjectsResult
{
    public sealed record Success(
        PagedResult<GetProjectsItem> Page
    ) : GetProjectsResult;
}
