namespace AnalyticDashboard.Api.Auth;

public sealed class AuthRateLimitWindow
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; }

    public AuthRateLimitWindow()
    {
    }

    public AuthRateLimitWindow(
        int permitLimit,
        int windowSeconds)
    {
        PermitLimit = permitLimit;
        WindowSeconds = windowSeconds;
    }
}
