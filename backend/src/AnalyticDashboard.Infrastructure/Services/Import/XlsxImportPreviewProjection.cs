using System.Globalization;
using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class XlsxImportPreviewProjection
{
    private const int MaxCellChars = 512;
    private const int MaxPreviewChars = 1_000_000;

    private int _remainingChars = MaxPreviewChars;
    private bool _hasTruncatedValues;

    public static XlsxImportPreview Create(XlsxWorksheetPreview preview, CancellationToken cancellationToken)
    {
        var projection = new XlsxImportPreviewProjection();
        var header = preview.Header is null
            ? null
            : projection.ProjectRow(preview.Header, cancellationToken);

        var rows = preview.Rows
            .Select(row => projection.ProjectRow(row, cancellationToken))
            .ToArray();

        var columns = preview.Columns.Select(column => new XlsxImportPreviewColumn(
            column.Column,
            column.Definition.Name,
            column.Definition.Type,
            column.Kind.ToString(),
            column.IssueCellCount,
            column.NumericPrecisionRisk,
            column.HeaderNameChanged
        )).ToArray();

        return new XlsxImportPreview(
            preview.Configuration,
            preview.SuggestedHasHeader,
            header,
            Array.AsReadOnly(columns),
            Array.AsReadOnly(rows),
            projection._hasTruncatedValues,
            preview.Rows.Count < preview.Configuration.Range.RowCount - (preview.Configuration.HasHeader ? 1 : 0)
        );
    }

    private XlsxImportPreviewRow ProjectRow(XlsxInterpretedRow row, CancellationToken cancellationToken)
    {
        var cells = new XlsxImportPreviewCell?[row.Cells.Count];

        for (var index = 0; index < cells.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (row.Cells[index] is { } cell)
            {
                cells[index] = ProjectCell(cell);
            }
        }

        return new XlsxImportPreviewRow(row.Row, row.StartColumn, Array.AsReadOnly(cells));
    }

    internal XlsxImportPreviewCell ProjectCell(XlsxInterpretedCell cell)
    {
        var rawValue = LimitText(cell.SourceValue.Value, out var rawTruncated, out var rawEscaped);
        var candidateValue = LimitText(cell.TemporalValue?.CandidateValue, out var candidateTruncated, out var candidateEscaped);
        var truncated = rawTruncated || candidateTruncated;

        _hasTruncatedValues |= truncated;

        return new XlsxImportPreviewCell(
            cell.SourceValue.Kind.ToString(),
            rawValue,
            candidateValue,
            cell.HasFormula,
            cell.NumberFormat?.Kind.ToString(),
            cell.NumberFormat?.Issue.ToString(),
            cell.TemporalValue?.Kind.ToString(),
            cell.TemporalValue?.Issue.ToString(),
            cell.TemporalValue?.OriginalUtcOffset,
            cell.HasIssue,
            cell.SourceValue.HasInvalidText,
            rawEscaped || candidateEscaped,
            truncated
        );
    }

    private string? LimitText(string? value, out bool truncated, out bool escaped)
    {
        truncated = false;
        escaped = false;

        if (value is null)
        {
            return null;
        }

        var limit = Math.Min(MaxCellChars, _remainingChars);
        var length = Math.Min(value.Length, limit);

        // A JSON string cannot represent an isolated UTF-16 surrogate reliably.
        // Show it as an explicit escape rather than silently replacing it.
        if (value.AsSpan(0, length).IndexOfAnyInRange('\uD800', '\uDFFF') < 0)
        {
            truncated = length < value.Length;
            _remainingChars -= length;
            return value[..length];
        }

        var builder = new StringBuilder(length);
        var index = 0;

        while (index < value.Length && builder.Length < limit)
        {
            var character = value[index];

            if (!char.IsSurrogate(character))
            {
                builder.Append(character);
                index++;
                continue;
            }

            if (char.IsSurrogatePair(value, index))
            {
                if (limit - builder.Length < 2)
                {
                    break;
                }

                builder.Append(character);
                builder.Append(value[index + 1]);
                index += 2;
                continue;
            }

            if (limit - builder.Length < 6)
            {
                break;
            }

            builder.Append("\\u");
            builder.Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
            escaped = true;
            index++;
        }

        truncated = index < value.Length;
        _remainingChars -= builder.Length;

        return builder.ToString();
    }
}
