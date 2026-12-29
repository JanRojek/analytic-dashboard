using System.Globalization;

using AnalyticDashboard.Application.Datasets.ImportSessions;

using DuckDB.NET.Data;
using DuckDB.NET.Native;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class DuckDbCsvRecordLimit
{
    public const int Bytes = 2_000_000;

    public static bool IsExceeded(DuckDBException exception)
    {
        // DuckDB 1.5.5 puts CSV line-size failures under InvalidInput, together with other parser errors.
        if (exception.ErrorType != DuckDBErrorType.InvalidInput
            || !exception.Message.StartsWith("Invalid Input Error: CSV Error on Line:", StringComparison.Ordinal))
        {
            return false;
        }

        // The original record precedes the diagnostic. Match the body immediately before the final options block.
        var options = exception.Message.LastIndexOf("\n  file = ", StringComparison.Ordinal);
        if (options < 0)
        {
            return false;
        }

        var diagnostic = exception.Message.AsSpan(0, options);
        var marker = FormattableString.Invariant($"\nMaximum line size of {Bytes} bytes exceeded. Actual Size:");
        var offset = diagnostic.LastIndexOf(marker, StringComparison.Ordinal);
        if (offset < 0)
        {
            return false;
        }

        var body = diagnostic[(offset + marker.Length)..];
        var sizeEnd = body.IndexOf(' ');
        return sizeEnd > 0
            && long.TryParse(body[..sizeEnd], NumberStyles.None, CultureInfo.InvariantCulture, out var size)
            && size >= Bytes && size <= long.MaxValue - 2
            && body[sizeEnd..].SequenceEqual(FormattableString.Invariant(
                $" bytes.\n\nPossible Solution: Change the maximum length size, e.g., max_line_size={size + 2}\n"));
    }

    public static CsvPreviewException CreateException() => new(
        CsvPreviewFailure.RecordTooLarge,
        FormattableString.Invariant(
        $"A record exceeds the maximum supported record size of {Bytes:N0} bytes.")
        + " The limit is measured in bytes, not characters."
        + " Record terminators can affect the maximum accepted length."
    );
}
