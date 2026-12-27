namespace AnalyticDashboard.Domain.ValueObjects;

public interface IImportPlan
{
    IImportConfiguration Configuration { get; }

    IReadOnlyList<ImportColumnDefinition> Columns { get; }

    int? ValidatedRowCount { get; }

    bool HasSameColumnNamesAs(IImportPlan other);
}
