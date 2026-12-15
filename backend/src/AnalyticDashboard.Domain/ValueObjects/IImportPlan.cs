namespace AnalyticDashboard.Domain.ValueObjects;

public interface IImportPlan
{
    IImportConfiguration Configuration { get; }

    int? ValidatedRowCount { get; }

    bool HasSameColumnNamesAs(IImportPlan other);
}
