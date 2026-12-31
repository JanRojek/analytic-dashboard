namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record DiagnosticIssue(string Code, int? Column = null, long Count = 1);
