namespace AnalyticDashboard.Api.Contracts.Projects;

public sealed record GetProjectsResponseItem(
    Guid Id,
    string Name,
    DateTime CreatedAtUtc
);
