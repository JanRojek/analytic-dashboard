namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class ImportSessionOptions
{
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(24);

    public int MaxActiveSessionsPerOwner { get; set; } = 5;
}
