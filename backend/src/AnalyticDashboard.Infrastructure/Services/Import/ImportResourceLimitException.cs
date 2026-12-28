namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class ImportResourceLimitException : Exception
{
    public ImportResourceLimitException(string stage, string unit, long limit, long observed, string? sheet = null)
        : base(Describe(stage, unit, limit, observed, sheet)) { }

    internal static string Describe(string stage, string unit, long limit, long observed, string? sheet = null) =>
        $"{stage}{(sheet is null ? "" : $" for worksheet '{sheet}'")} exceeds the limit of "
            + $"{limit:N0} {unit} (observed {observed:N0}).";
}
