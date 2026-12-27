namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record ImportColumnDefinition(
    string Name,
    string Type,
    string? DateFormat = null
);
