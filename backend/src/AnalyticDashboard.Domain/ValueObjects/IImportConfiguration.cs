using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Domain.ValueObjects;

public interface IImportConfiguration
{
    bool SupportsSourceFormat(ImportSourceFormat sourceFormat);
}
