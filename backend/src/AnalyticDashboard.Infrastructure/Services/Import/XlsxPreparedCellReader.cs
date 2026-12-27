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
                yield return ApplyCorrection(corrections[correctionIndex++]);
            }

            if (correctionIndex < corrections.Count
                && (corrections[correctionIndex].Row, corrections[correctionIndex].Column) == coordinate)
            {
                yield return ApplyCorrection(corrections[correctionIndex++], cell);
            }
            else
            {
                yield return new XlsxPreparedCell(cell);
            }
        }

        while (correctionIndex < corrections.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return ApplyCorrection(corrections[correctionIndex++]);
        }
    }

    private static XlsxPreparedCell ApplyCorrection(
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
