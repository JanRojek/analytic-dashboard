namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class ImportArtifactRetentionOptions
{
    public long OwnerBudgetBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public long HostBudgetBytes { get; set; } = 8L * 1024 * 1024 * 1024;
}
