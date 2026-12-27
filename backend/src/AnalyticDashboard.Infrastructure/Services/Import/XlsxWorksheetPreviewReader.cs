using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxWorksheetPreviewReader
{
    public const int MaxPreviewRows = 100;

    private readonly XlsxWorkbookReader _workbookReader;

    public XlsxWorksheetPreviewReader(XlsxWorkbookReader workbookReader)
    {
        _workbookReader = workbookReader;
    }

    public XlsxWorksheetPreview Read(
        string sourcePath,
        XlsxImportConfiguration configuration,
        int maxDataRows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDataRows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDataRows, MaxPreviewRows);

        cancellationToken.ThrowIfCancellationRequested();

        var sample = _workbookReader.ReadPreviewRows(
            sourcePath,
            configuration,
            maxDataRows + (configuration.HasHeader ? 1 : 0),
            cancellationToken
        ).ToArray();

        var suggestedHasHeader = SuggestHeader(sample);
        var header = configuration.HasHeader ? sample[0] : null;
        var rows = configuration.HasHeader ? sample[1..] : sample;

        var names = CreateColumnNames(header, configuration.Range.ColumnCount);
        var columns = new XlsxPreviewColumn[configuration.Range.ColumnCount];

        for (var index = 0; index < columns.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var inference = new XlsxPreviewColumnInference();

            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                inference.Observe(row.Cells[index]);
            }

            var (name, headerNameChanged) = names[index];

            columns[index] = inference.Build(
                configuration.Range.StartColumn + index,
                name,
                headerNameChanged
            );
        }

        return new XlsxWorksheetPreview(
            configuration,
            suggestedHasHeader,
            header,
            Array.AsReadOnly(columns),
            Array.AsReadOnly(rows)
        );
    }

    private static bool? SuggestHeader(IReadOnlyList<XlsxInterpretedRow> sample)
    {
        if (sample.Count < 2)
        {
            return null;
        }

        var first = sample[0].Cells;

        // A unique row of text labels followed by typed data is evidence of
        // a header. A row of text followed only by text is ambiguous.
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        var looksLikeHeader = true;

        foreach (var cell in first)
        {
            if (cell is not { HasIssue: false, HasFormula: false }
                || cell.SourceValue.Kind != XlsxCellValueKind.Text
                || GetHeaderName(cell) is not { } name
                || !names.Add(name))
            {
                looksLikeHeader = false;
                break;
            }
        }

        var hasTypedData = false;

        for (var index = 1; index < sample.Count && !hasTypedData; index++)
        {
            hasTypedData = sample[index].Cells.Any(IsTypedValue);
        }

        if (!hasTypedData)
        {
            return null;
        }

        if (looksLikeHeader)
        {
            return true;
        }

        // An entirely numeric/typed first row is more likely data. A mixed,
        // missing, or invalid row remains ambiguous.
        return first.All(IsTypedValue)
            ? false
            : null;
    }

    private static bool IsTypedValue(XlsxInterpretedCell? cell)
    {
        return cell is { HasIssue: false }
            && cell.SourceValue.Kind is (
                XlsxCellValueKind.Number
                or XlsxCellValueKind.Boolean
                or XlsxCellValueKind.IsoDate);
    }

    private static string? GetHeaderName(XlsxInterpretedCell? cell)
    {
        if (cell is null || cell.HasIssue)
        {
            return null;
        }

        var name = cell.TemporalValue?.CandidateValue ?? cell.SourceValue.Value;

        return XlsxPreviewColumnName.IsValid(name) ? name : null;
    }

    private static (string Name, bool HeaderNameChanged)[] CreateColumnNames(
        XlsxInterpretedRow? header,
        int columnCount)
    {
        var names = new (string Name, bool HeaderNameChanged)[columnCount];
        var originalNames = new string?[columnCount];

        if (header is not null)
        {
            for (var index = 0; index < columnCount; index++)
            {
                originalNames[index] = GetHeaderName(header.Cells[index]);
            }
        }

        HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);

        foreach (var name in originalNames)
        {
            if (name is not null)
            {
                reserved.Add(name);
            }
        }

        for (var index = 0; index < columnCount; index++)
        {
            var original = originalNames[index];

            if (original is not null && used.Add(original))
            {
                names[index] = (
                    original,
                    !string.Equals(
                        original,
                        header?.Cells[index]?.SourceValue.Value,
                        StringComparison.Ordinal)
                );
                continue;
            }

            var baseName = original ?? $"Column{index + 1}";
            var name = baseName;

            for (var suffix = 2; reserved.Contains(name) || !used.Add(name); suffix++)
            {
                var ending = $"_{suffix}";
                var length = Math.Min(baseName.Length, XlsxPreviewColumnName.MaxLength - ending.Length);

                if (length > 0 && char.IsHighSurrogate(baseName[length - 1]))
                {
                    length--;
                }

                name = baseName[..length] + ending;
            }

            names[index] = (name, header is not null);
        }

        return names;
    }
}
