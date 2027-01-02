using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class XlsxDiagnosticRow(ImportDiagnosticIndex sink, XlsxImportConfiguration configuration)
{
    private readonly List<XlsxPreparedCell> _cells = [];
    private readonly List<DiagnosticIssue> _issues = [];
    private int _row;

    internal void Observe(XlsxPreparedCell prepared, XlsxValidationIssueKind? issue)
    {
        if (prepared.Cell.Row != _row)
        {
            Flush();
            _row = prepared.Cell.Row;
        }
        if (!sink.BudgetExceeded)
            _cells.Add(prepared);
        if (issue.HasValue)
            _issues.Add(new DiagnosticIssue("value." + issue, prepared.Cell.Column));
    }

    internal void Flush()
    {
        if (_issues.Count != 0)
        {
            // Repeated shared strings can expand a single row dramatically. Count a lower bound
            // before allocating escaped representations. The writer enforces the exact byte limit.
            var minimumBytes = 0L;
            foreach (var prepared in _cells)
            {
                minimumBytes += MinimumBytes(prepared.Cell.SourceValue.Value);
                if (prepared.IsManualCorrection)
                    minimumBytes += MinimumBytes(prepared.OriginalCell?.SourceValue.Value);
            }
            var detail = sink.CanStoreDetail(minimumBytes) ? _cells.Select(Project).ToArray() : [];
            sink.Append(new DiagnosticRecord(_row, configuration.Range.StartColumn, configuration.Range.ColumnCount,
                null, _issues.ToArray(), Sheet: configuration.SheetName, Cells: detail));
        }
        _cells.Clear();
        _issues.Clear();
    }

    private static long MinimumBytes(string? value) =>
        value is null ? 0 : (XlsxTextValue.HasInvalidText(value) ? 6L : 1L) * value.Length;

    internal static DiagnosticCell Project(XlsxPreparedCell prepared)
    {
        var cell = prepared.Cell;
        var source = cell.SourceValue;
        var original = prepared.IsManualCorrection ? prepared.OriginalCell?.SourceValue : source;
        var kind = source.Kind == XlsxCellValueKind.Blank ? "null"
            : source.Kind == XlsxCellValueKind.Text && source.Value == "" ? "emptyText" : "value";
        var value = Printable(source.Value, out var escaped);
        var originalValue = Printable(prepared.IsManualCorrection ? original?.Value : null, out var originalEscaped);
        return new DiagnosticCell(cell.Column, kind, value, original?.Kind.ToString() ?? "missing",
            originalValue, cell.TemporalValue?.CandidateValue, EscapedUtf16: escaped, OriginalEscapedUtf16: originalEscaped,
            IsCorrection: prepared.IsManualCorrection);
    }

    private static string? Printable(string? text, out bool escaped)
    {
        // JSON replaces isolated surrogates. Preserve every UTF-16 unit for invalid Excel text.
        escaped = text is not null && XlsxTextValue.HasInvalidText(text);
        if (!escaped)
        {
            return text;
        }
        var result = new System.Text.StringBuilder(text!.Length);
        foreach (var ch in text)
        {
            result.Append("\\u").Append(((int)ch).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }
}

