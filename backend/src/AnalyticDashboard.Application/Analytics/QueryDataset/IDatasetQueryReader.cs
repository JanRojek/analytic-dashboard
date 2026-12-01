using AnalyticDashboard.Domain.Analytics;

namespace AnalyticDashboard.Application.Analytics.QueryDataset;

public interface IDatasetQueryReader
{
    Task<DatasetQueryReadResult> ReadAsync(
        string storageKey,
        string groupByColumn,
        string measureColumn,
        AggregationType aggregation,
        CancellationToken cancellationToken
    );
}
