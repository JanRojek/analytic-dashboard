using System.Data.Common;
using System.Globalization;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class DelimitedValueValidator
{
    private const int MaxIssues = 100;
    private const int MaxValueLength = 256;

    public static async Task<string> CheckAsync(
        DuckDBCommand command,
        string csvRead,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken,
        bool preparedRecords,
        Action<long, int, string>? report = null)
    {
        var checkedColumns = plan.Columns.Select((column, index) => (column, index))
            .Where(item => CsvReadSql.RequiresCheck(item.column.Type))
            .ToArray();

        if (checkedColumns.Length == 0)
        {
            return "*";
        }

        var decimals = checkedColumns.Select(item => DecimalType.TryParse(item.column.Type, out var type)
            ? (DecimalType?)type : null).ToArray();
        var temporal = checkedColumns.Select(item => ImportColumnSchema.IsTemporalType(item.column.Type)).ToArray();
        var fields = checkedColumns.Select((item, index) =>
        {
            var name = CsvReadSql.Identifier(item.column.Name);
            var safe = temporal[index] ? "FALSE" : SafeValue(name, item.column.Type);
            return $"CASE WHEN {safe} THEN NULL ELSE {name} END AS raw_{index}";
        });
        var candidates = checkedColumns.Select((item, index) =>
        {
            var type = item.column.Type;
            var converted = type == "BOOLEAN" || decimals[index] is not null || temporal[index]
                ? "NULL"
                : $"TRY_CAST(raw_{index} AS {type})";
            return $"raw_{index}, {converted}";
        });

        var filter = string.Join(" OR ", checkedColumns.Select((_, index) => $"raw_{index} IS NOT NULL"));
        command.CommandText = $"""
            SELECT record_number, {string.Join(", ", candidates)} FROM (
                SELECT row_number() OVER () AS record_number, {string.Join(", ", fields)}
                FROM {csvRead}
            ) AS input_values
            WHERE {filter}
            """;

        command.UseStreamingMode = true;
        var normalize = new HashSet<string>();
        var lastValid = new string?[checkedColumns.Length];
        var temporalSamples = new Dictionary<string, string>();
        var issues = new List<DelimitedValueIssue>();
        long count = 0;
        var headerRows = plan.Configuration.HasHeader ? 1 : 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < checkedColumns.Length; i++)
            {
                var raw = 1 + 2 * i;
                if (reader.IsDBNull(raw))
                {
                    continue;
                }

                var (column, index) = checkedColumns[i];
                var value = reader.GetString(raw);
                if (value == lastValid[i])
                {
                    continue;
                }

                var issue = temporal[i]
                    ? TemporalText.Validate(value, column)?.ToString()
                    : CheckValue(reader, raw + 1, column.Type, decimals[i], value)?.ToString();

                if (issue is null)
                {
                    if (column.Type == "BOOLEAN" || decimals[i] is not null)
                    {
                        normalize.Add(column.Type);
                    }

                    if (temporal[i] && !TemporalText.IsCanonicalUtc(value, column.Type))
                    {
                        temporalSamples[column.Name] = value;
                    }

                    if (value.Length <= MaxValueLength)
                    {
                        lastValid[i] = value;
                    }

                    continue;
                }

                count++;
                if (report is not null)
                {
                    report(reader.GetInt64(0), index + 1, issue);
                    continue;
                }

                if (issues.Count < MaxIssues)
                {
                    var length = Math.Min(value.Length, MaxValueLength);
                    if (length < value.Length && char.IsHighSurrogate(value[length - 1]))
                    {
                        length--;
                    }

                    issues.Add(new DelimitedValueIssue(
                        reader.GetInt64(0) + headerRows, index + 1, column.Name, column.Type,
                        issue, value[..length], length < value.Length, preparedRecords
                    ));
                }
            }
        }

        command.UseStreamingMode = false;
        if (report is not null)
        {
            return "*";
        }

        if (count != 0)
        {
            throw new DelimitedValueValidationException(new DelimitedValueDiagnostics(count, issues, count > issues.Count));
        }

        // Only noncanonical spellings need the managed converter during COPY.
        // In particular, DuckDB can reject an exact 1e-38 or round a long mantissa.
        var functions = new Dictionary<string, string>();
        foreach (var type in normalize)
        {
            var function = $"normalize_import_{functions.Count}";
            DecimalType.TryParse(type, out var decimalType);
            ((DuckDBConnection)command.Connection!).RegisterScalarFunction<string, string>(function, value =>
            {
                if (value is null)
                {
                    return string.Empty;
                }

                if (type == "BOOLEAN" && NumericConversion.TryBoolean(value, out var flag))
                {
                    return flag ? "true" : "false";
                }

                if (type != "BOOLEAN" && ExactNumber.TryParse(value, out var number)
                    && NumericConversion.CheckDecimal(number, decimalType, out var normalized) is null)
                {
                    return normalized!;
                }

                throw new InvalidDataException("A value no longer matches the validated schema.");
            });
            functions.Add(type, function);
        }

        return string.Join(", ", plan.Columns.Select((column, index) =>
        {
            var name = CsvReadSql.Identifier(column.Name);
            if (!CsvReadSql.RequiresCheck(column.Type))
            {
                return name;
            }

            if (ImportColumnSchema.IsTemporalType(column.Type))
            {
                if (!temporalSamples.TryGetValue(column.Name, out var cached))
                {
                    return $"{TemporalText.Projection(name, column.Type)} AS {name}";
                }

                var functionName = $"normalize_temporal_{index}";
                // Reuse a single normalization per column for repeated values.
                var cachedValue = NormalizeTemporal(cached, column);
                ((DuckDBConnection)command.Connection!).RegisterScalarFunction<string, string>(functionName, value =>
                {
                    if (value is null)
                    {
                        return string.Empty;
                    }

                    if (value == cached)
                    {
                        return cachedValue;
                    }

                    return NormalizeTemporal(value, column);
                });
                var input = $"CASE WHEN {name} IS NULL THEN NULL ELSE {functionName}({name}) END";
                return $"{TemporalText.Projection(input, column.Type)} AS {name}";
            }

            var source = functions.TryGetValue(column.Type, out var function)
                ? $"CASE WHEN {name} IS NULL OR {SafeValue(name, column.Type)} THEN {name} ELSE {function}({name}) END"
                : name;
            if (DecimalType.TryParse(column.Type, out var decimalType))
            {
                return $"{DecimalProjection(source, decimalType)} AS {name}";
            }

            return $"CAST({source} AS {column.Type}) AS {name}";
        }));
    }

    private static string NormalizeTemporal(string value, ImportColumnDefinition column)
    {
        if (TemporalText.Convert(value, column, out var normalized) is not null)
        {
            throw new InvalidDataException("A temporal value no longer matches the validated schema.");
        }

        return normalized!;
    }

    private static string DecimalProjection(string source, DecimalType type)
    {
        if (type.Precision <= 18)
        {
            return $"CAST({source} AS {type})";
        }

        // SafeValue and the managed normalizer both produce fixed-point text at the
        // target scale. Its signed, unscaled value fits in HUGEINT (at most 38 digits).
        // Multiplication by an exact decimal unit restores the scale without division,
        // which DuckDB would evaluate as DOUBLE.
        var digits = type.Scale == 0 ? source : $"replace({source}, '.', '')";
        var wide = $"CAST({digits} AS HUGEINT)";
        if (type.Scale > 0)
        {
            var unit = $"0.{new string('0', type.Scale - 1)}1";
            wide = $"CAST({wide} AS DECIMAL(38,0)) * CAST({unit} AS DECIMAL({type.Scale},{type.Scale}))";
        }

        wide = $"CAST({wide} AS {type})";

        if (type.Scale > 18)
        {
            return wide;
        }

        // A short spelling fits in the 64-bit representation at the same scale.
        return $"CASE WHEN strlen({source}) <= 18 THEN CAST({source} AS DECIMAL(18,{type.Scale})) "
            + $"ELSE {wide} END";
    }

    private static string SafeValue(string name, string type)
    {
        if (type == "BOOLEAN")
        {
            // DuckDB only accepts the textual boolean tokens and literal 0/1 here.
            return $"TRY_CAST({name} AS BOOLEAN) IS NOT NULL AND "
                + $"lower({name}) IN ('0', '1', 'true', 'false', 't', 'f', 'yes', 'no', 'y', 'n')";
        }

        if (DecimalType.TryParse(type, out var decimalType))
        {
            // Fixed-point spelling with exactly the target scale and a bounded
            // integer part needs no rounding. Signed zero must go through .NET.
            var integerDigits = decimalType.Precision - decimalType.Scale;
            var whole = integerDigits == 0 ? "0" : $"[0-9]{{1,{integerDigits}}}";
            var fraction = decimalType.Scale == 0 ? "" : $"[.][0-9]{{{decimalType.Scale}}}";
            return $"regexp_full_match({name}, '-?{whole}{fraction}') AND NOT starts_with({name}, '-0')";
        }

        if (NumericConversion.IsIntegerType(type))
        {
            return $"CAST(TRY_CAST({name} AS {type}) AS VARCHAR) = {name}";
        }

        // A plain decimal limited to digits10 has a unique decimal round trip
        // through a correctly rounded IEEE value. Counting the point and sign
        // too bounds the magnitude and keeps every nonzero value normal.
        // Exponents, special tokens, negative zero and longer spellings are
        // checked against the actual candidate in .NET.
        var digits = type == "FLOAT" ? 6 : 15;
        return $"strlen({name}) <= {digits} AND regexp_full_match({name}, '-?[0-9]+([.][0-9]+)?') "
            + $"AND NOT starts_with({name}, '-0')";
    }

    private static NumericIssue? CheckValue(
        DbDataReader reader, int index, string type, DecimalType? decimalType, string source)
    {
        if (type == "BOOLEAN")
        {
            return NumericConversion.TryBoolean(source, out _) ? null : NumericIssue.TypeMismatch;
        }

        if (decimalType is not null || type is "FLOAT" or "DOUBLE")
        {
            if (!ExactNumber.TryParse(source, out var exact))
            {
                return NumericIssue.TypeMismatch;
            }

            if (decimalType is { } target)
            {
                return NumericConversion.CheckDecimal(exact, target, out _);
            }

            var issue = NumericConversion.CheckFloatingPoint(exact, type, out var expected);
            if (issue is not null)
            {
                return issue;
            }

            if (reader.IsDBNull(index))
            {
                return NumericIssue.TypeMismatch;
            }

            double actual = type == "FLOAT" ? reader.GetFloat(index) : reader.GetDouble(index);
            return BitConverter.DoubleToInt64Bits(actual) == BitConverter.DoubleToInt64Bits(expected)
                ? null : NumericIssue.NumericPrecisionLoss;
        }

        var integerIssue = NumericConversion.Check(source, type, out var normalized);
        if (integerIssue is not null)
        {
            return integerIssue;
        }

        return !reader.IsDBNull(index) && Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture) == normalized
            ? null : NumericIssue.NumericPrecisionLoss;
    }
}
