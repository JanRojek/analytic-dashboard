using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxWorkbookReaderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadMetadata_ShouldPreserveSheetOrderVisibilityAndDateSystem(bool uses1904DateSystem)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            using (var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook))
            {
                var workbookPart = document.AddWorkbookPart();
                workbookPart.Workbook = new Workbook();

                if (uses1904DateSystem)
                {
                    workbookPart.Workbook.AppendChild(new WorkbookProperties { Date1904 = true });
                }

                var sheets = workbookPart.Workbook.AppendChild(new Sheets());

                AddSheet("Sales", 1, null);
                AddSheet("Customers", 2, SheetStateValues.Hidden);
                AddSheet("Internal", 3, SheetStateValues.VeryHidden);

                workbookPart.Workbook.Save();

                void AddSheet(string name, uint sheetId, SheetStateValues? state)
                {
                    var part = workbookPart.AddNewPart<WorksheetPart>();
                    part.Worksheet = new Worksheet(new SheetData());
                    part.Worksheet.Save();

                    var sheet = new Sheet
                    {
                        Id = workbookPart.GetIdOfPart(part),
                        Name = name,
                        SheetId = sheetId
                    };

                    if (state.HasValue)
                    {
                        sheet.State = state.Value;
                    }

                    sheets.AppendChild(sheet);
                }
            }

            var metadata = new XlsxWorkbookReader().ReadMetadata(
                path,
                CancellationToken.None
            );

            Assert.Equal(uses1904DateSystem, metadata.Uses1904DateSystem);

            Assert.Equal(
                [
                    new XlsxWorksheetInfo("Sales", XlsxWorksheetVisibility.Visible),
                    new XlsxWorksheetInfo("Customers", XlsxWorksheetVisibility.Hidden),
                    new XlsxWorksheetInfo("Internal", XlsxWorksheetVisibility.VeryHidden)
                ],
                metadata.Worksheets
            );
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadMetadata_ShouldRespectCancellationBeforeOpeningFile()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => new XlsxWorkbookReader().ReadMetadata(
            "nonexistent.xlsx",
            cts.Token
        ));
    }

    [Theory]
    [InlineData(false, "45293")]
    [InlineData(true, "43831")]
    public void ReadInterpretedCells_ShouldDecodeValuesAndFormats(
        bool uses1904DateSystem,
        string serial)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            var stylesheet = new Stylesheet(
                new NumberingFormats(
                    new NumberingFormat
                    {
                        NumberFormatId = 164,
                        FormatCode = "[>=45000]yyyy-mm-dd;0"
                    }),
                new CellFormats(
                    new CellFormat { NumberFormatId = 0 },
                    new CellFormat { NumberFormatId = 14 },
                    new CellFormat { NumberFormatId = 46 },
                    new CellFormat { NumberFormatId = 49 },
                    new CellFormat { NumberFormatId = 164 },
                    new CellFormat { NumberFormatId = 18 })
            );

            CreateWorkbook(
                path,
                uses1904DateSystem,
                $"""
                 <sheetData>
                     <row r="1">
                         <c r="A1"><v>999</v></c>
                     </row>
                     <row r="2">
                         <c r="A2"><v>999</v></c>
                         <c r="B2" s="1"><v>{serial}.5</v></c>
                         <c r="C2" s="2"><v>1.5</v></c>
                         <c r="D2" s="1" t="s"><v>0</v></c>
                         <c r="E2" s="999" t="d"><v>2024-01-02T12:30:00Z</v></c>
                         <c r="F2" t="str"><f>""</f><v></v></c>
                         <c r="G2"><f>1+2</f></c>
                         <c r="H2" t="e"><v>#DIV/0!</v></c>
                         <c r="I2" s="3"><v>123</v></c>
                         <c r="J2" s="4"><v>45293</v></c>
                         <c r="K2" s="5"><v>1.5</v></c>
                         <c r="L2" t="b"><v>1</v></c>
                         <c r="M2"><v>999</v></c>
                     </row>
                     <row r="3">
                         <c r="B3"><f>1+2</f><v>3</v></c>
                         <c r="D3" s="1"/>
                         <c r="J3" s="4"><v>15</v></c>
                     </row>
                 </sheetData>
                 """,
                stylesheet,
                ["Sales"]
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(2, 3, 2, 12),
                false
            );

            var cells = new XlsxWorkbookReader().ReadInterpretedCells(
                path,
                configuration,
                CancellationToken.None
            ).ToDictionary(cell => (cell.Row, cell.Column));

            Assert.Equal(14, cells.Count);

            var date = cells[(2, 2)];
            Assert.False(date.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Number, $"{serial}.5"), date.SourceValue);
            Assert.Equal(XlsxNumberFormatKind.Date, date.NumberFormat?.Kind);
            Assert.Equal(XlsxNumberFormatKind.DateTime, date.TemporalValue?.Kind);
            Assert.Equal("2024-01-02T12:00:00.000000", date.TemporalValue?.CandidateValue);

            var duration = cells[(2, 3)];
            Assert.False(duration.HasIssue);
            Assert.Equal(XlsxNumberFormatKind.Duration, duration.TemporalValue?.Kind);
            Assert.Equal("129600000000", duration.TemporalValue?.CandidateValue);

            var text = cells[(2, 4)];
            Assert.False(text.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, "Sales"), text.SourceValue);
            Assert.Null(text.NumberFormat);
            Assert.Null(text.TemporalValue);

            var isoDate = cells[(2, 5)];
            Assert.False(isoDate.HasIssue);
            Assert.Equal("Z", isoDate.TemporalValue?.OriginalUtcOffset);
            Assert.Equal("2024-01-02T12:30:00.000000Z", isoDate.TemporalValue?.CandidateValue);
            Assert.Null(isoDate.NumberFormat);

            var emptyFormulaResult = cells[(2, 6)];
            Assert.False(emptyFormulaResult.HasIssue);
            Assert.True(emptyFormulaResult.HasFormula);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, ""), emptyFormulaResult.SourceValue);

            var missingFormulaResult = cells[(2, 7)];
            Assert.True(missingFormulaResult.HasIssue);
            Assert.True(missingFormulaResult.HasFormula);
            Assert.Equal(XlsxCellValueKind.MissingFormulaResult, missingFormulaResult.SourceValue.Kind);

            var error = cells[(2, 8)];
            Assert.True(error.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Error, "#DIV/0!"), error.SourceValue);

            var numericWithTextFormat = cells[(2, 9)];
            Assert.False(numericWithTextFormat.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Number, "123"), numericWithTextFormat.SourceValue);
            Assert.Equal(XlsxNumberFormatKind.Text, numericWithTextFormat.NumberFormat?.Kind);
            Assert.Null(numericWithTextFormat.TemporalValue);

            var customDate = cells[(2, 10)];
            Assert.False(customDate.HasIssue);
            Assert.Equal(XlsxNumberFormatKind.Date, customDate.TemporalValue?.Kind);
            Assert.Equal(
                uses1904DateSystem ? "2028-01-03" : "2024-01-02",
                customDate.TemporalValue?.CandidateValue
            );

            var invalidTime = cells[(2, 11)];
            Assert.True(invalidTime.HasIssue);
            Assert.Equal("1.5", invalidTime.SourceValue.Value);
            Assert.Equal(XlsxTemporalConversionIssue.TimeOutsideDay, invalidTime.TemporalValue?.Issue);
            Assert.Null(invalidTime.TemporalValue?.CandidateValue);

            Assert.Equal(
                new XlsxCellValue(XlsxCellValueKind.Boolean, "true"),
                cells[(2, 12)].SourceValue
            );

            var cachedFormula = cells[(3, 2)];
            Assert.True(cachedFormula.HasFormula);
            Assert.False(cachedFormula.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Number, "3"), cachedFormula.SourceValue);

            var blank = cells[(3, 4)];
            Assert.False(blank.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Blank, null), blank.SourceValue);
            Assert.Null(blank.NumberFormat);
            Assert.Null(blank.TemporalValue);

            var customNumber = cells[(3, 10)];
            Assert.False(customNumber.HasIssue);
            Assert.Equal(XlsxNumberFormatKind.Number, customNumber.NumberFormat?.Kind);
            Assert.Null(customNumber.TemporalValue);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadInterpretedCells_ShouldPreserveAmbiguousOrInvalidStyles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <cols>
                    <col min="2" max="3" style="1"/>
                    <col min="3" max="4" style="0"/>
                    <col min="6" max="6" style="invalid"/>
                    <col min="7" max="7"/>
                </cols>
                <sheetData>
                    <row r="1" s="1" customFormat="1">
                        <c r="A1"><v>45293</v></c>
                        <c r="B1" s="0"><v>45293</v></c>
                        <c r="C1" s="1"><v>45293</v></c>
                    </row>
                    <row r="2">
                        <c r="A2"><v>45293</v></c>
                        <c r="B2"><v>45293</v></c>
                        <c r="C2"><v>45293</v></c>
                        <c r="D2"><v>45293</v></c>
                        <c r="E2" s="invalid"><v>45293</v></c>
                        <c r="F2"><v>45293</v></c>
                        <c r="G2"><v>45293</v></c>
                    </row>
                    <row r="3" s="invalid" customFormat="1">
                        <c r="A3"><v>45293</v></c>
                        <c r="B3" s="0"><v>45293</v></c>
                        <c r="C3" t="inlineStr"><is><t>Text</t></is></c>
                        <c r="F3" s="1"><v>45293</v></c>
                    </row>
                    <row r="4" s="1" customFormat="0">
                        <c r="A4"><v>45293</v></c>
                        <c r="B4"><v>45293</v></c>
                        <c r="D4" s="1"><v>45293</v></c>
                    </row>
                    <row r="5" s="1">
                        <c r="A5"><v>45293</v></c>
                    </row>
                </sheetData>
                """,
                new Stylesheet(
                    new CellFormats(
                        new CellFormat { NumberFormatId = 0 },
                        new CellFormat { NumberFormatId = 14 }))
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 5, 1, 7),
                false
            );

            var cells = new XlsxWorkbookReader().ReadInterpretedCells(
                path,
                configuration,
                CancellationToken.None
            ).ToDictionary(cell => (cell.Row, cell.Column));

            foreach (var position in new[] { (1, 1), (2, 2), (2, 3), (4, 2) })
            {
                var cell = cells[position];

                Assert.True(cell.HasIssue);
                Assert.Equal(XlsxNumberFormatIssue.AmbiguousStyle, cell.NumberFormat?.Issue);
                Assert.Equal("45293", cell.SourceValue.Value);
                Assert.Null(cell.TemporalValue);
            }

            foreach (var position in new[] { (2, 5), (2, 6), (3, 1) })
            {
                var cell = cells[position];

                Assert.True(cell.HasIssue);
                Assert.Equal(XlsxNumberFormatIssue.InvalidStyle, cell.NumberFormat?.Issue);
                Assert.Equal("45293", cell.SourceValue.Value);
                Assert.Null(cell.TemporalValue);
            }

            foreach (var position in new[] { (1, 2), (2, 1), (2, 4), (2, 7), (3, 2), (4, 1), (5, 1) })
            {
                var cell = cells[position];

                Assert.False(cell.HasIssue);
                Assert.Equal(XlsxNumberFormatKind.Number, cell.NumberFormat?.Kind);
                Assert.Null(cell.TemporalValue);
            }

            foreach (var position in new[] { (1, 3), (3, 6), (4, 4) })
            {
                var cell = cells[position];

                Assert.False(cell.HasIssue);
                Assert.Equal("2024-01-02", cell.TemporalValue?.CandidateValue);
            }

            var text = cells[(3, 3)];
            Assert.False(text.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, "Text"), text.SourceValue);
            Assert.Null(text.NumberFormat);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadInterpretedCells_ShouldPreserveTemporalIssues()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1">
                        <c r="A1" s="1"><v>60.5</v></c>
                        <c r="B1" t="d"><v>2024-01-02T12:30:00.1234567+02:00</v></c>
                        <c r="C1" s="999"><v>45293</v></c>
                        <c r="D1" t="d"><v>2024-02-30</v></c>
                    </row>
                    <row r="5" s="1">
                        <c r="A5"><v>45293</v></c>
                    </row>
                </sheetData>
                """,
                new Stylesheet(
                    new CellFormats(
                        new CellFormat { NumberFormatId = 0 },
                        new CellFormat { NumberFormatId = 14 }))
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 1, 1, 4),
                false
            );

            var cells = new XlsxWorkbookReader().ReadInterpretedCells(
                path,
                configuration,
                CancellationToken.None
            ).ToArray();

            Assert.Equal(4, cells.Length);
            Assert.All(cells, cell => Assert.True(cell.HasIssue));

            Assert.Equal("60.5", cells[0].SourceValue.Value);
            Assert.Equal(
                XlsxTemporalConversionIssue.NonexistentExcelDate,
                cells[0].TemporalValue?.Issue
            );
            Assert.Null(cells[0].TemporalValue?.CandidateValue);

            Assert.Equal("2024-01-02T12:30:00.1234567+02:00", cells[1].SourceValue.Value);
            Assert.Equal(
                XlsxTemporalConversionIssue.PrecisionLoss
                    | XlsxTemporalConversionIssue.OffsetNormalizationRequired,
                cells[1].TemporalValue?.Issue
            );
            Assert.Equal("2024-01-02T10:30:00.123457Z", cells[1].TemporalValue?.CandidateValue);
            Assert.Equal("+02:00", cells[1].TemporalValue?.OriginalUtcOffset);

            Assert.Equal("45293", cells[2].SourceValue.Value);
            Assert.Equal(XlsxNumberFormatIssue.InvalidStyle, cells[2].NumberFormat?.Issue);
            Assert.Null(cells[2].TemporalValue);

            Assert.Equal("2024-02-30", cells[3].SourceValue.Value);
            Assert.Equal(XlsxTemporalConversionIssue.InvalidIsoValue, cells[3].TemporalValue?.Issue);
            Assert.Null(cells[3].TemporalValue?.CandidateValue);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadInterpretedCells_ShouldStopWhenCancelled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1">
                        <c r="A1"><v>1</v></c>
                        <c r="B1"><v>2</v></c>
                    </row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 1, 1, 2),
                false
            );

            using var cts = new CancellationTokenSource();

            using var enumerator = new XlsxWorkbookReader().ReadInterpretedCells(
                path,
                configuration,
                cts.Token
            ).GetEnumerator();

            Assert.True(enumerator.MoveNext());
            Assert.Equal("1", enumerator.Current.SourceValue.Value);
            Assert.False(enumerator.Current.HasIssue);
            Assert.Equal(XlsxNumberFormatKind.Number, enumerator.Current.NumberFormat?.Kind);

            cts.Cancel();

            Assert.Throws<OperationCanceledException>(() => enumerator.MoveNext());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadInterpretedCells_ShouldRejectColumnDefinitionsAfterSheetData()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1"><c r="A1"><v>45293</v></c></row>
                </sheetData>
                <cols>
                    <col min="1" max="1" style="1"/>
                </cols>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 1, 1, 1),
                false
            );

            Assert.Throws<InvalidDataException>(() => new XlsxWorkbookReader().ReadInterpretedCells(
                path,
                configuration,
                CancellationToken.None
            ).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadRows_ShouldPreserveSelectedRangeAndMissingCells(bool hasHeader)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1">
                        <c r="C1"><v>99</v></c>
                    </row>
                    <row r="3">
                        <c r="B3"><v>99</v></c>
                        <c r="C3"><v>10</v></c>
                        <c r="E3" t="inlineStr"><is><t></t></is></c>
                        <c r="F3"/>
                        <c r="G3"><v>99</v></c>
                    </row>
                    <row r="5">
                        <c r="D5" t="e"><v>#N/A</v></c>
                        <c r="F5" t="str"><f>""</f><v></v></c>
                    </row>
                    <row r="6"/>
                    <row r="9">
                        <c r="C9"><v>99</v></c>
                    </row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(2, 8, 3, 6),
                hasHeader
            );

            var rows = new XlsxWorkbookReader().ReadRows(
                path,
                configuration,
                CancellationToken.None
            ).ToArray();

            Assert.Equal(Enumerable.Range(2, 7), rows.Select(row => row.Row));

            Assert.DoesNotContain(
                rows,
                row => row.StartColumn != 3 || row.Cells.Count != 4
            );

            foreach (var index in new[] { 0, 2, 4, 5, 6 })
            {
                Assert.All(rows[index].Cells, cell => Assert.Null(cell));
            }

            var number = Assert.IsType<XlsxInterpretedCell>(rows[1].Cells[0]);
            Assert.Equal(3, number.Row);
            Assert.Equal(3, number.Column);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Number, "10"), number.SourceValue);
            Assert.False(number.HasIssue);

            Assert.Null(rows[1].Cells[1]);

            var emptyText = Assert.IsType<XlsxInterpretedCell>(rows[1].Cells[2]);
            Assert.Equal(5, emptyText.Column);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, ""), emptyText.SourceValue);

            var blank = Assert.IsType<XlsxInterpretedCell>(rows[1].Cells[3]);
            Assert.Equal(6, blank.Column);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Blank, null), blank.SourceValue);

            Assert.Null(rows[3].Cells[0]);

            var error = Assert.IsType<XlsxInterpretedCell>(rows[3].Cells[1]);
            Assert.Equal(5, error.Row);
            Assert.Equal(4, error.Column);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Error, "#N/A"), error.SourceValue);
            Assert.True(error.HasIssue);

            Assert.Null(rows[3].Cells[2]);

            var emptyFormulaResult = Assert.IsType<XlsxInterpretedCell>(rows[3].Cells[3]);
            Assert.True(emptyFormulaResult.HasFormula);
            Assert.False(emptyFormulaResult.HasIssue);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, ""), emptyFormulaResult.SourceValue);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadRows_ShouldReturnAllRowsForEmptyWorksheet()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(path, false, "<sheetData/>");

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(4, 6, 2, 4),
                false
            );

            var rows = new XlsxWorkbookReader().ReadRows(
                path,
                configuration,
                CancellationToken.None
            ).ToArray();

            Assert.Equal(Enumerable.Range(4, 3), rows.Select(row => row.Row));

            Assert.All(rows, row =>
            {
                Assert.Equal(2, row.StartColumn);
                Assert.Equal(3, row.Cells.Count);
                Assert.All(row.Cells, cell => Assert.Null(cell));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadRows_ShouldRespectCancellationWhileEmittingMissingRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(path, false, "<sheetData/>");

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 100, 1, 1),
                false
            );

            using var cts = new CancellationTokenSource();

            using var enumerator = new XlsxWorkbookReader().ReadRows(
                path,
                configuration,
                cts.Token
            ).GetEnumerator();

            Assert.True(enumerator.MoveNext());
            Assert.Equal(1, enumerator.Current.Row);
            Assert.Null(Assert.Single(enumerator.Current.Cells));

            cts.Cancel();

            Assert.Throws<OperationCanceledException>(() => enumerator.MoveNext());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadRows_ShouldNotSkipStructuralErrorsAfterSelectedRange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1"><c r="A1"><v>1</v></c></row>
                    <row r="2"><c r="A2"><v>2</v></c></row>
                    <row r="2"><c r="A2"><v>3</v></c></row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 1, 1, 1),
                false
            );

            Assert.Throws<InvalidDataException>(() => new XlsxWorkbookReader().ReadRows(
                path,
                configuration,
                CancellationToken.None
            ).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadPreviewRows_ShouldStopAfterRequestedRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1"><c r="A1"><v>1</v></c></row>
                    <row r="2"><c r="A2"><v>2</v></c></row>
                    <row r="2"><c r="A2"><v>3</v></c></row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 5, 1, 1),
                false
            );

            var reader = new XlsxWorkbookReader();

            var rows = reader.ReadPreviewRows(
                path,
                configuration,
                2,
                CancellationToken.None
            ).ToArray();

            Assert.Equal(new[] { 1, 2 }, rows.Select(row => row.Row));
            Assert.Equal(
                new[] { "1", "2" },
                rows.Select(row => Assert.IsType<XlsxInterpretedCell>(
                    Assert.Single(row.Cells)).SourceValue.Value)
            );

            Assert.Throws<InvalidDataException>(() => reader.ReadRows(
                path,
                configuration,
                CancellationToken.None
            ).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadPreviewRows_ShouldPreserveEmptyRowsWithoutReadingLaterCells()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="500"><c r="A1"><v>9</v></c></row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(2, 600, 1, 2),
                false
            );

            var reader = new XlsxWorkbookReader();

            var rows = reader.ReadPreviewRows(
                path,
                configuration,
                2,
                CancellationToken.None
            ).ToArray();

            Assert.Equal(new[] { 2, 3 }, rows.Select(row => row.Row));

            Assert.All(rows, row =>
            {
                Assert.Equal(1, row.StartColumn);
                Assert.Equal(2, row.Cells.Count);
                Assert.All(row.Cells, cell => Assert.Null(cell));
            });

            Assert.Throws<InvalidDataException>(() => reader.ReadRows(
                path,
                configuration,
                CancellationToken.None
            ).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(100, 2)]
    [InlineData(int.MaxValue, 2)]
    public void ReadPreviewRows_ShouldClampToConfiguredRange(int maxRows, int expectedRows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="5"><c r="B5" t="inlineStr"><is><t>Price</t></is></c></row>
                    <row><c/><c><v>12</v></c></row>
                    <row r="7"><c r="A7"><v>3</v></c></row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(5, 6, 2, 2),
                true
            );

            var rows = new XlsxWorkbookReader().ReadPreviewRows(
                path,
                configuration,
                maxRows,
                CancellationToken.None
            ).ToArray();

            Assert.Equal(Enumerable.Range(5, expectedRows), rows.Select(row => row.Row));

            var header = Assert.IsType<XlsxInterpretedCell>(Assert.Single(rows[0].Cells));
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, "Price"), header.SourceValue);

            if (expectedRows == 2)
            {
                var cell = Assert.IsType<XlsxInterpretedCell>(Assert.Single(rows[1].Cells));
                Assert.Equal(6, cell.Row);
                Assert.Equal(2, cell.Column);
                Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Number, "12"), cell.SourceValue);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ReadPreviewRows_ShouldRejectNonPositiveLimit(int maxRows)
    {
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1, 5, 1, 1),
            false
        );

        Assert.Throws<ArgumentOutOfRangeException>(() => new XlsxWorkbookReader().ReadPreviewRows(
            Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx"),
            configuration,
            maxRows,
            CancellationToken.None
        ).ToArray());
    }

    [Theory]
    [InlineData("""<row r="1"><c r="A1"/><c r="A1"/></row>""")]
    [InlineData("""<row r="abc"><c r="A1"/></row>""")]
    public void ReadPreviewRows_ShouldRejectStructuralErrorsInsidePreview(string row)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(path, false, $"<sheetData>{row}</sheetData>");

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 5, 1, 1),
                false
            );

            Assert.Throws<InvalidDataException>(() => new XlsxWorkbookReader().ReadPreviewRows(
                path,
                configuration,
                2,
                CancellationToken.None
            ).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadPreviewRows_ShouldRespectCancellationBeforeOpeningFile()
    {
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1, 5, 1, 1),
            false
        );

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => new XlsxWorkbookReader().ReadPreviewRows(
            Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx"),
            configuration,
            2,
            cts.Token
        ).ToArray());
    }

    [Fact]
    public void DetectUsedRange_ShouldIgnoreDimensionFormattingAndMergeExtent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <dimension ref="A1:XFD1048576"/>
                <cols>
                    <col min="1" max="16384" style="1"/>
                    <col min="7" max="7" hidden="1"/>
                </cols>
                <sheetData>
                    <row r="1" s="1"><c r="A1" s="1"/></row>
                    <row r="5"><c r="D5" t="inlineStr"><is><t>Price</t></is></c></row>
                    <row r="6"><c r="A6"><v></v></c></row>
                    <row r="7" hidden="1"><c r="G7"><v>10</v></c></row>
                    <row r="1048576"><c r="XFD1048576" s="1"/></row>
                </sheetData>
                <mergeCells count="1">
                    <mergeCell ref="D5:J5"/>
                </mergeCells>
                """
            );

            var range = new XlsxWorkbookReader().DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            );

            Assert.Equal(new XlsxCellRange(5, 7, 4, 7), range);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DetectUsedRange_ShouldIncludeDataOutsideDeclaredDimension()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <dimension ref="A1"/>
                <sheetData>
                    <row r="5">
                        <c r="D5"><v>1</v></c>
                    </row>
                    <row>
                        <c r="B6"><v>2</v></c>
                        <c><v>3</v></c>
                    </row>
                    <row r="100000">
                        <c r="Z100000"><v>4</v></c>
                    </row>
                </sheetData>
                """
            );

            var range = new XlsxWorkbookReader().DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            );

            Assert.Equal(new XlsxCellRange(5, 100000, 2, 26), range);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""<c r="C4"><v>0</v></c>""", XlsxCellValueKind.Number, "0")]
    [InlineData("""<c r="C4" t="b"><v>0</v></c>""", XlsxCellValueKind.Boolean, "false")]
    [InlineData("""<c r="C4" t="inlineStr"><is><t></t></is></c>""", XlsxCellValueKind.Text, "")]
    [InlineData("""<c r="C4" t="inlineStr"><is><t xml:space="preserve"> </t></is></c>""", XlsxCellValueKind.Text, " ")]
    [InlineData("""<c r="C4" t="s"><v>0</v></c>""", XlsxCellValueKind.Text, "")]
    [InlineData("""<c r="C4" t="str"><v></v></c>""", XlsxCellValueKind.Text, "")]
    [InlineData("""<c r="C4" t="str"><f>""</f><v></v></c>""", XlsxCellValueKind.Text, "")]
    [InlineData("""<c r="C4"><f>1+2</f></c>""", XlsxCellValueKind.MissingFormulaResult, null)]
    [InlineData("""<c r="C4"><f>1+2</f><v></v></c>""", XlsxCellValueKind.MissingFormulaResult, null)]
    [InlineData("""<c r="C4" t="e"><v>#N/A</v></c>""", XlsxCellValueKind.Error, "#N/A")]
    [InlineData("""<c r="C4" t="d"><v>2024-01-02</v></c>""", XlsxCellValueKind.IsoDate, "2024-01-02")]
    public void DetectUsedRange_ShouldIncludeEveryNonBlankValue(
        string cell,
        XlsxCellValueKind kind,
        string? value)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                $"""
                 <sheetData>
                     <row r="1"><c r="A1"/></row>
                     <row r="4">{cell}</row>
                     <row r="10"><c r="Z10"><v/></c></row>
                 </sheetData>
                 """,
                sharedStrings: [""]
            );

            var reader = new XlsxWorkbookReader();

            var range = reader.DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            );

            Assert.Equal(new XlsxCellRange(4, 4, 3, 3), range);

            var configuration = new XlsxImportConfiguration("Sales", range!, false);

            var result = Assert.Single(reader.ReadInterpretedCells(
                path,
                configuration,
                CancellationToken.None
            ));

            Assert.Equal(new XlsxCellValue(kind, value), result.SourceValue);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""<sheetData/>""")]
    [InlineData("""
                <dimension ref="A1:XFD1048576"/>
                <sheetData>
                    <row r="1"><c r="A1" s="1"/><c r="B1" t="inlineStr"/></row>
                    <row r="2"><c r="A2"><v/></c><c r="B2" t="str"/></row>
                    <row r="3"><c r="A3" t="s"/><c r="B3" t="b"/></row>
                    <row r="4"><c r="A4" t="d"/><c r="B4" t="e"/></row>
                    <row r="1048576"><c r="XFD1048576" s="1"/></row>
                </sheetData>
                """)]
    public void DetectUsedRange_ShouldReturnNullForEmptyWorksheet(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(path, false, content);

            var range = new XlsxWorkbookReader().DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            );

            Assert.Null(range);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""<c r="F8" t="s"><v>99</v></c>""")]
    [InlineData("""<c r="F8" t="unknown"/>""")]
    [InlineData("""<c r="F8" t="b"><v/></c>""")]
    [InlineData("""<c r="F8" t="inlineStr"><v/></c>""")]
    [InlineData("""<c r="F8"><is><t>unexpected</t></is></c>""")]
    public void DetectUsedRange_ShouldNotHideMalformedCellValues(string cell)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                $"<sheetData><row r=\"8\">{cell}</row></sheetData>"
            );

            var reader = new XlsxWorkbookReader();

            var range = reader.DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            );

            Assert.Equal(new XlsxCellRange(8, 8, 6, 6), range);

            var configuration = new XlsxImportConfiguration("Sales", range!, false);

            Assert.Throws<InvalidDataException>(() => reader.ReadInterpretedCells(
                path,
                configuration,
                CancellationToken.None
            ).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DetectUsedRange_ShouldNotTruncateWideOrSparseWorksheet()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                false,
                """
                <sheetData>
                    <row r="1"><c r="A1"><v>1</v></c></row>
                    <row r="1048576"><c r="XFD1048576"><v>2</v></c></row>
                </sheetData>
                """
            );

            var range = new XlsxWorkbookReader().DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            );

            Assert.Equal(
                new XlsxCellRange(1, XlsxCellRange.MaxRows, 1, XlsxCellRange.MaxColumns),
                range
            );
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""<dimension ref="A1"/>""")]
    [InlineData("""<sheetData><row r="1"><c r="A1"><v>1</v></c></row><row r="1"/></sheetData>""")]
    [InlineData("""<sheetData><row r="1"><c r="A1"><v>1</v></c><c r="A1"/></row></sheetData>""")]
    [InlineData("""<sheetData><row r="1"><c r="A1"><v>1</v></c></row><row r="2"><c r="A3"/></row></sheetData>""")]
    public void DetectUsedRange_ShouldRejectInvalidWorksheetStructure(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(path, false, content);

            Assert.Throws<InvalidDataException>(() => new XlsxWorkbookReader().DetectUsedRange(
                path,
                "Sales",
                CancellationToken.None
            ));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DetectUsedRange_ShouldRespectCancellationBeforeOpeningFile()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => new XlsxWorkbookReader().DetectUsedRange(
            "nonexistent.xlsx",
            "Sales",
            cts.Token
        ));
    }

    private static void CreateWorkbook(
        string path,
        bool uses1904DateSystem,
        string worksheetContent,
        Stylesheet? stylesheet = null,
        string[]? sharedStrings = null)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);

        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook(
            new WorkbookProperties { Date1904 = uses1904DateSystem }
        );

        if (stylesheet is not null)
        {
            var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
            stylesPart.Stylesheet = stylesheet;
            stylesPart.Stylesheet.Save();
        }

        if (sharedStrings is not null)
        {
            var sharedStringsPart = workbookPart.AddNewPart<SharedStringTablePart>();
            sharedStringsPart.SharedStringTable = new SharedStringTable(
                sharedStrings.Select(value => new SharedStringItem(new Text(value)))
            );

            sharedStringsPart.SharedStringTable.Save();
        }

        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();

        var xml = $"""
                   <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                       {worksheetContent}
                   </worksheet>
                   """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));

        worksheetPart.FeedData(stream);

        workbookPart.Workbook.AppendChild(new Sheets(
            new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                Name = "Sales",
                SheetId = 1
            }
        ));

        workbookPart.Workbook.Save();
    }
}
