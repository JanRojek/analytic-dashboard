using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxImportPreviewProjectionTests
{
    [Fact]
    public void Create_ShouldLimitTotalTextWithoutChangingInferredSchemaOrSourceRows()
    {
        const int rowCount = 100;
        const int columnCount = 20;
        var text = new string('x', 512);
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1, rowCount, 1, columnCount),
            false
        );

        var rows = Enumerable.Range(1, rowCount)
            .Select(row => new XlsxInterpretedRow(
                row,
                1,
                Enumerable.Range(1, columnCount)
                    .Select(column => new XlsxInterpretedCell(
                        row,
                        column,
                        new XlsxCellValue(XlsxCellValueKind.Text, text),
                        false
                    ))
                    .ToArray()
            ))
            .ToArray();

        var columns = Enumerable.Range(1, columnCount)
            .Select(column => new XlsxPreviewColumn(
                column,
                new ImportColumnDefinition($"Column{column}", "VARCHAR"),
                XlsxPreviewColumnKind.Text,
                0,
                false,
                false
            ))
            .ToArray();

        var source = new XlsxWorksheetPreview(configuration, null, null, columns, rows);

        var preview = XlsxImportPreviewProjection.Create(source, CancellationToken.None);

        Assert.Equal(rowCount, preview.Rows.Count);
        Assert.False(preview.HasMoreRows);
        Assert.True(preview.HasTruncatedValues);
        Assert.Equal(1_000_000, preview.Rows.SelectMany(row => row.Cells)
            .Sum(cell => cell!.RawValue!.Length));
        Assert.Equal(text, preview.Rows[0].Cells[0]!.RawValue);
        Assert.True(preview.Rows[^1].Cells[^1]!.IsTruncated);
        Assert.Equal(string.Empty, preview.Rows[^1].Cells[^1]!.RawValue);
        Assert.Equal(text, source.Rows[^1].Cells[^1]!.SourceValue.Value);
        Assert.Equal(columns.Select(column => column.Definition.Type),
            preview.Columns.Select(column => column.SuggestedType));
    }
}
