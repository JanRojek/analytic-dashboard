using System.Text;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class XlsxPreparedCellReader
{
    public static IEnumerable<XlsxPreparedCell> ReadCells(
        XlsxWorkbookReader workbookReader,
        string path,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        var configuration = plan.Configuration;
        var resources = workbookReader.Resources;
        resources.CheckRange(configuration);
        long bytes = 0;
        var corrections = plan.ManualCorrections;
        var correctionIndex = 0;

        // Both streams are sorted by coordinates. Merge them without expanding
        // missing rows or cells into a dense grid.
        foreach (var cell in workbookReader.ReadInterpretedCells(path, configuration, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (configuration.HasHeader && cell.Row == configuration.Range.StartRow)
            {
                continue;
            }

            var coordinate = (cell.Row, cell.Column);

            while (correctionIndex < corrections.Count
                && (corrections[correctionIndex].Row, corrections[correctionIndex].Column).CompareTo(coordinate) < 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return CheckText(ApplyCorrection(corrections[correctionIndex++]));
            }

            if (correctionIndex < corrections.Count
                && (corrections[correctionIndex].Row, corrections[correctionIndex].Column) == coordinate)
            {
                yield return CheckText(ApplyCorrection(corrections[correctionIndex++], cell));
            }
            else
            {
                yield return CheckText(new XlsxPreparedCell(cell));
            }
        }

        while (correctionIndex < corrections.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return CheckText(ApplyCorrection(corrections[correctionIndex++]));
        }

        XlsxPreparedCell CheckText(XlsxPreparedCell prepared)
        {
            var cell = prepared.Cell;
            var source = cell.SourceValue;
            if (source.Value is not { } value || (source.Kind != XlsxCellValueKind.Text
                && plan.Columns[cell.Column - configuration.Range.StartColumn].Type != "VARCHAR"))
            {
                return prepared;
            }

            resources.CheckCellText(value.Length, configuration.SheetName);
            bytes += Encoding.UTF8.GetByteCount(value);
            if (bytes > resources.MaxExpandedTextBytes)
            {
                throw new ImportResourceLimitException("XLSX expanded text after corrections", "UTF-8 bytes",
                    resources.MaxExpandedTextBytes, bytes, configuration.SheetName);
            }

            return prepared;
        }
    }

    internal static XlsxPreparedCell ApplyCorrection(
        XlsxManualCorrection correction,
        XlsxInterpretedCell? originalCell = null)
    {
        // A replacement is literal input, not a formula or an Excel serial date.
        var value = new XlsxCellValue(
            correction.Replacement is null ? XlsxCellValueKind.Blank : XlsxCellValueKind.Text,
            correction.Replacement
        );

        return new XlsxPreparedCell(
            new XlsxInterpretedCell(correction.Row, correction.Column, value, false),
            IsManualCorrection: true,
            OriginalCell: originalCell
        );
    }
}
