namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record DiagnosticGroup(string Code, long Occurrences, long Records, long Available);
