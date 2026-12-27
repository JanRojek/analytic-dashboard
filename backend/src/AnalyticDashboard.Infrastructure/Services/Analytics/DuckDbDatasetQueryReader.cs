using System.Globalization;

using AnalyticDashboard.Application.Analytics.QueryDataset;
using AnalyticDashboard.Domain.Analytics;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;
using DuckDB.NET.Native;

namespace AnalyticDashboard.Infrastructure.Services.Analytics;

public sealed class DuckDbDatasetQueryReader : IDatasetQueryReader
{
    private readonly DuckDbParquetExecutor _executor;

    private const int TopGroupLimit = 20;

    public DuckDbDatasetQueryReader(
        DuckDbParquetExecutor executor)
    {
        _executor = executor;
    }

    public async Task<DatasetQueryReadResult> ReadAsync(
        string storageKey,
        string groupByColumn,
        string measureColumn,
        AggregationType aggregation,
        CancellationToken cancellationToken)
    {
        return await _executor.ExecuteAsync<DatasetQueryReadResult>(
            storageKey,
            async (connection, parquetPath, ct) =>
            {
                var schema = await DuckDbSchema.ReadAsync(
                    connection,
                    parquetPath,
                    ct
                );

                var groupBy = schema.SingleOrDefault(
                    column => column.Name == groupByColumn
                );

                if (groupBy is null)
                {
                    return new DatasetQueryReadResult.InvalidQuery(
                        $"Column '{groupByColumn}' does not exist."
                    );
                }

                var measure = schema.SingleOrDefault(
                    column => column.Name == measureColumn
                );

                if (measure is null)
                {
                    return new DatasetQueryReadResult.InvalidQuery(
                        $"Column '{measureColumn}' does not exist."
                    );
                }

                if (aggregation != AggregationType.Count
                    && !measure.IsNumeric())
                {
                    return new DatasetQueryReadResult.InvalidQuery(
                        $"Column '{measureColumn}' is not numeric."
                    );
                }

                try
                {
                    var rows = await ExecuteAggregationAsync(
                        connection, parquetPath, groupBy, measure, aggregation, ct);
                    if (rows.Any(row => !double.IsFinite(row.Value)))
                    {
                        return new DatasetQueryReadResult.InvalidQuery("The aggregation produced a non-finite value.");
                    }

                    return new DatasetQueryReadResult.Success(rows);
                }
                catch (DuckDBException exception) when (exception.ErrorType == DuckDBErrorType.OutOfRange)
                {
                    return new DatasetQueryReadResult.InvalidQuery("The aggregation exceeds the supported numeric range.");
                }
            },
            cancellationToken
        );
    }

    private static async Task<IReadOnlyList<DatasetQueryReadResult.Row>> ExecuteAggregationAsync(
        DuckDBConnection connection,
        string parquetPath,
        DuckDbColumn groupBy,
        DuckDbColumn measure,
        AggregationType aggregation,
        CancellationToken cancellationToken)
    {
        var quotedGroupBy = groupBy.QuotedName;
        var quotedMeasure = measure.QuotedName;
        if (measure.IsExact && aggregation == AggregationType.Average)
        {
            return await ReadExactAveragesAsync(connection, parquetPath, groupBy, measure, cancellationToken);
        }

        var exact = measure.IsExact || aggregation == AggregationType.Count;

        var aggregationExpression = aggregation switch
        {
            AggregationType.Sum => measure.SumExpression,

            AggregationType.Average => $"AVG({quotedMeasure})",

            AggregationType.Min => $"MIN({quotedMeasure})",

            AggregationType.Max => $"MAX({quotedMeasure})",

            AggregationType.Count => $"COUNT({quotedMeasure})",

            _ => throw new InvalidOperationException(
                "Unsupported aggregation type."
            )
        };

        var otherAggregationExpression = aggregation switch
        {
            AggregationType.Sum => "SUM(value)",

            AggregationType.Count => "SUM(value)",

            AggregationType.Average => "SUM(value * measure_count) / NULLIF(SUM(measure_count), 0)",

            AggregationType.Min => "MIN(value)",

            AggregationType.Max => "MAX(value)",

            _ => throw new InvalidOperationException(
                "Unsupported aggregation type."
            )
        };

        var groupedValue = exact ? aggregationExpression : $"CAST({aggregationExpression} AS DOUBLE)";
        var havingClause = aggregation == AggregationType.Count
            ? string.Empty
            : $"HAVING {aggregationExpression} IS NOT NULL";

        await using var command = connection.CreateCommand();

        command.CommandText = $"""
            WITH grouped AS (
                SELECT
                    {groupBy.AsText(quotedGroupBy)} AS label,
                    {groupedValue} AS value,
                    COUNT({quotedMeasure}) AS measure_count
                FROM read_parquet($parquetPath)
                GROUP BY {quotedGroupBy}
                {havingClause}
            ),
            ranked AS (
                SELECT
                    label,
                    value,
                    measure_count,
                    ROW_NUMBER() OVER (
                        ORDER BY value DESC NULLS LAST, label ASC NULLS LAST
                    ) AS position
                FROM grouped
            ),
            other_aggregate AS (
                SELECT
                    COUNT(*) AS omitted_count,
                    {otherAggregationExpression} AS other_value
                FROM ranked
                WHERE position > {TopGroupLimit}
            ),
            combined AS (
                SELECT
                    label,
                    value,
                    0 AS is_other,
                    position
                FROM ranked
                WHERE position <= {TopGroupLimit}

                UNION ALL

                SELECT
                    'Other (' || CAST(omitted_count AS VARCHAR) || ')' AS label,
                    other_value AS value,
                    1 AS is_other,
                    CAST(NULL AS BIGINT) AS position
                FROM other_aggregate
                WHERE omitted_count > 0
            )
            SELECT
                label,
                CAST(value AS {(exact ? "VARCHAR" : "DOUBLE")})
            FROM combined
            ORDER BY is_other ASC, position ASC NULLS LAST;
       """;

        command.Parameters.Add(
            new DuckDBParameter(
                "parquetPath",
                parquetPath
            )
        );

        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken
        );

        var rows = new List<DatasetQueryReadResult.Row>();

        while (await reader.ReadAsync(cancellationToken))
        {
            var label = reader.IsDBNull(0)
                ? null
                : reader.GetString(0);

            if (!exact)
            {
                rows.Add(new DatasetQueryReadResult.Row(label, reader.GetDouble(1)));
                continue;
            }

            var text = reader.GetString(1);
            if (aggregation == AggregationType.Sum && measure.NeedsWideSum)
            {
                text = ExactSum.Format(ExactSum.Read(text, 1).Units, measure.Scale);
            }

            rows.Add(new DatasetQueryReadResult.Row(label, double.Parse(text, CultureInfo.InvariantCulture), text));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<DatasetQueryReadResult.Row>> ReadExactAveragesAsync(
        DuckDBConnection connection,
        string parquetPath,
        DuckDbColumn groupBy,
        DuckDbColumn measure,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {groupBy.AsText(groupBy.QuotedName)}, CAST({measure.SumExpression} AS VARCHAR),
                   COUNT({measure.QuotedName})
            FROM read_parquet($parquetPath)
            WHERE {measure.QuotedName} IS NOT NULL
            GROUP BY {groupBy.QuotedName}
            """;
        command.Parameters.Add(new DuckDBParameter("parquetPath", parquetPath));
        command.UseStreamingMode = true;

        // Compare rational means by cross multiplication. Keep only the best
        // groups and accumulate the original sums and counts of the rest.
        var top = new PriorityQueue<MeanGroup, MeanGroup>();
        var other = new ExactSum();
        var omitted = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = new MeanGroup(reader.IsDBNull(0) ? null : reader.GetString(0),
                ExactSum.Read(reader.GetString(1), reader.GetInt64(2)));
            if (top.Count < TopGroupLimit)
            {
                top.Enqueue(group, group);
                continue;
            }

            var excluded = top.EnqueueDequeue(group, group);
            other = other.Add(excluded.Sum);
            omitted++;
        }

        var rows = new List<DatasetQueryReadResult.Row>(top.Count + 1);
        while (top.TryDequeue(out var group, out _))
        {
            rows.Add(group.ToRow(measure.Scale));
        }

        rows.Reverse();
        if (omitted > 0)
        {
            rows.Add(new MeanGroup($"Other ({omitted})", other).ToRow(measure.Scale));
        }

        return rows;
    }

    private readonly record struct MeanGroup(string? Label, ExactSum Sum) : IComparable<MeanGroup>
    {
        public int CompareTo(MeanGroup other)
        {
            var comparison = Sum.CompareMean(other.Sum);
            if (comparison != 0)
            {
                return comparison;
            }

            // The queue removes the lowest mean, then the last label (NULL last).
            if (Label is null || other.Label is null)
            {
                return Label is null ? (other.Label is null ? 0 : -1) : 1;
            }

            // DuckDB sorts UTF-8 by code point, unlike UTF-16 ordinal comparison.
            var left = other.Label.EnumerateRunes();
            var right = Label.EnumerateRunes();
            while (left.MoveNext())
            {
                if (!right.MoveNext())
                {
                    return 1;
                }

                var order = left.Current.Value.CompareTo(right.Current.Value);
                if (order != 0)
                {
                    return order;
                }
            }

            return right.MoveNext() ? -1 : 0;
        }

        public DatasetQueryReadResult.Row ToRow(int scale)
        {
            var average = Sum.Average(scale);
            return new DatasetQueryReadResult.Row(Label, average.Value, average.ExactValue, average.IsApproximate);
        }
    }
}
