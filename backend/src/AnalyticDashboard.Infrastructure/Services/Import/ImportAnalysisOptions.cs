namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class ImportAnalysisOptions
{
    public long IndexBytes { get; set; } = 32 * 1024 * 1024;
    public int Slots { get; set; } = 16;
    public int OwnerSlots { get; set; } = 2;
    public int RetentionMinutes { get; set; } = 10;
}
