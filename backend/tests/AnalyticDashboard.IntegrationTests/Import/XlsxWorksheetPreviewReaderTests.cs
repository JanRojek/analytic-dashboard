using System.Text;

using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxWorksheetPreviewReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_ShouldSuggestHeaderWithoutChangingConfiguration(bool hasHeader)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                """
                <sheetData>
                    <row r="2">
                        <c r="B2" t="inlineStr"><is><t>Name</t></is></c>
                        <c r="C2" t="inlineStr"><is><t>Price</t></is></c>
                    </row>
                    <row r="3">
                        <c r="B3" t="inlineStr"><is><t>Chair</t></is></c>
                        <c r="C3"><v>12.5</v></c>
                    </row>
                    <row r="4">
                        <c r="B4" t="inlineStr"><is><t>Desk</t></is></c>
                        <c r="C4"><v>24</v></c>
                    </row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(2, 4, 2, 3),
                hasHeader
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                2,
                CancellationToken.None
            );

            Assert.True(preview.SuggestedHasHeader is true);
            Assert.Equal(hasHeader, preview.Configuration.HasHeader);
            Assert.Equal(new[] { 2, 3 }, preview.Columns.Select(column => column.Column));

            if (hasHeader)
            {
                Assert.Equal(2, Assert.IsType<XlsxInterpretedRow>(preview.Header).Row);
                Assert.Equal(new[] { 3, 4 }, preview.Rows.Select(row => row.Row));
                Assert.Equal(new[] { "Name", "Price" }, preview.Columns.Select(column => column.Definition.Name));
                Assert.Equal(new[] { "VARCHAR", "DOUBLE" }, preview.Columns.Select(column => column.Definition.Type));
                Assert.Equal(XlsxPreviewColumnKind.Number, preview.Columns[1].Kind);
            }
            else
            {
                Assert.Null(preview.Header);
                Assert.Equal(new[] { 2, 3 }, preview.Rows.Select(row => row.Row));
                Assert.Equal(new[] { "Column1", "Column2" }, preview.Columns.Select(column => column.Definition.Name));
                Assert.Equal("VARCHAR", preview.Columns[1].Definition.Type);
                Assert.Equal(XlsxPreviewColumnKind.Mixed, preview.Columns[1].Kind);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("<c><v>1</v></c>", "<c><v>2</v></c>", false)]
    [InlineData("<c t=\"inlineStr\"><is><t>Alice</t></is></c>", "<c t=\"inlineStr\"><is><t>Bob</t></is></c>", null)]
    [InlineData("<c/>", "<c><v>2</v></c>", null)]
    [InlineData("<c t=\"inlineStr\"><is><t>Price</t></is></c>", "<c/>", null)]
    public void Read_ShouldKeepAmbiguousFirstRow(string first, string second, bool? expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(path, $"<sheetData><row>{first}</row><row>{second}</row></sheetData>");

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 2, 1, 1),
                false
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                2,
                CancellationToken.None
            );

            Assert.Equal(expected, preview.SuggestedHasHeader);
            Assert.Equal(new[] { 1, 2 }, preview.Rows.Select(row => row.Row));
            Assert.Null(preview.Header);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_ShouldGenerateUniqueNamesWithoutReplacingExistingLabels()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                """
                <sheetData>
                    <row r="4">
                        <c r="B4" t="inlineStr"><is><t>Price</t></is></c>
                        <c r="C4" t="inlineStr"><is><t>price</t></is></c>
                        <c r="D4" t="inlineStr"><is><t>Price_2</t></is></c>
                        <c r="F4" t="inlineStr"><is><t>Column4</t></is></c>
                        <c r="G4" t="inlineStr"><is><t>bad_x0000_name</t></is></c>
                        <c r="H4" t="e"><v>#N/A</v></c>
                        <c r="I4"><v>2026</v></c>
                        <c r="J4" t="inlineStr"><is><t>bad_xD800_name</t></is></c>
                        <c r="K4" t="inlineStr"><is><t>Price 😀</t></is></c>
                    </row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(4, 5, 2, 11),
                true
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                100,
                CancellationToken.None
            );

            Assert.Equal(
                new[]
                {
                    "Price", "price_3", "Price_2", "Column4_2", "Column4",
                    "Column6", "Column7", "2026", "Column9", "Price 😀"
                },
                preview.Columns.Select(column => column.Definition.Name)
            );

            Assert.Equal(
                new[] { false, true, false, true, false, true, true, false, true, false },
                preview.Columns.Select(column => column.HeaderNameChanged)
            );

            var header = Assert.IsType<XlsxInterpretedRow>(preview.Header);
            Assert.Equal("price", header.Cells[1]!.SourceValue.Value);
            Assert.Null(header.Cells[3]);
            Assert.Equal("bad\0name", header.Cells[5]!.SourceValue.Value);
            Assert.Equal("#N/A", header.Cells[6]!.SourceValue.Value);
            Assert.Equal("bad\uD800name", header.Cells[8]!.SourceValue.Value);
            Assert.DoesNotContain(
                preview.Columns,
                column => column.Definition.Type != "VARCHAR" || column.Kind != XlsxPreviewColumnKind.Unknown
            );

            ImportColumnSchema.Validate(preview.Columns.Select(column => column.Definition).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("12", "-3", "BIGINT", false)]
    [InlineData("1e2", "-2.0", "BIGINT", false)]
    [InlineData("9223372036854775807", "-9223372036854775808", "BIGINT", false)]
    [InlineData("9007199254740993", "1", "BIGINT", false)]
    [InlineData("12", "0.5", "DOUBLE", false)]
    [InlineData("9007199254740992", "0.5", "DOUBLE", false)]
    [InlineData("9007199254740993", "0.5", "DECIMAL(17,1)", true)]
    [InlineData("0.5", "9007199254740993", "DECIMAL(17,1)", true)]
    [InlineData("9223372036854775808", "0.5", "DOUBLE", false)]
    [InlineData("9223372036854775809", "0.5", "DECIMAL(20,1)", true)]
    [InlineData("18446744073709551616", "1", "DECIMAL(20,0)", true)]
    [InlineData("170141183460469231731687303715884105727", "340282366920938463463374607431768211455", "VARCHAR", true)]
    [InlineData("0.1", "0.10000000000000001", "DOUBLE", false)]
    [InlineData("0.10000000000000000001", "0.5", "DECIMAL(20,20)", true)]
    [InlineData("1e-400", "0", "VARCHAR", true)]
    [InlineData("-0", "1", "DOUBLE", false)]
    public void Read_ShouldInferNumericTypeWithoutDiscardingPrecision(
        string first,
        string second,
        string expectedType,
        bool precisionRisk)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                $"""
                 <sheetData>
                     <row r="1"><c r="A1"><v>{first}</v></c></row>
                     <row r="2"><c r="A2"><v>{second}</v></c></row>
                 </sheetData>
                 """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 2, 1, 1),
                false
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                2,
                CancellationToken.None
            );

            var column = Assert.Single(preview.Columns);

            Assert.Equal(expectedType, column.Definition.Type);
            Assert.Equal(XlsxPreviewColumnKind.Number, column.Kind);
            Assert.Equal(precisionRisk, column.NumericPrecisionRisk);
            Assert.Equal(0, column.IssueCellCount);
            Assert.Equal(first, Assert.Single(preview.Rows[0].Cells)!.SourceValue.Value);
            Assert.Equal(second, Assert.Single(preview.Rows[1].Cells)!.SourceValue.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_ShouldDistinguishMissingValuesEmptyTextAndIssues()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                """
                <sheetData>
                    <row r="1">
                        <c r="A1"><v>12</v></c>
                        <c r="B1"><v>12</v></c>
                        <c r="C1"><v>12</v></c>
                        <c r="D1"><f>1+2</f></c>
                        <c r="E1" t="b"><v>1</v></c>
                        <c r="G1"><v>120</v></c>
                    </row>
                    <row r="2">
                        <c r="A2"/>
                        <c r="B2" t="str"><f>""</f><v></v></c>
                        <c r="C2" t="e"><v>#DIV/0!</v></c>
                        <c r="D2" t="e"><v>#N/A</v></c>
                        <c r="E2" t="b"><v>0</v></c>
                        <c r="G2" t="inlineStr"><is><t>N/A</t></is></c>
                    </row>
                    <row r="3">
                        <c r="C3"><f>1+2</f></c>
                        <c r="G3"><v>175</v></c>
                    </row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 3, 1, 7),
                false
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                3,
                CancellationToken.None
            );

            Assert.Equal(
                new[] { "BIGINT", "VARCHAR", "BIGINT", "VARCHAR", "BOOLEAN", "VARCHAR", "VARCHAR" },
                preview.Columns.Select(column => column.Definition.Type)
            );
            Assert.Equal(
                new[]
                {
                    XlsxPreviewColumnKind.Number,
                    XlsxPreviewColumnKind.Mixed,
                    XlsxPreviewColumnKind.Number,
                    XlsxPreviewColumnKind.Unknown,
                    XlsxPreviewColumnKind.Boolean,
                    XlsxPreviewColumnKind.Unknown,
                    XlsxPreviewColumnKind.Mixed
                },
                preview.Columns.Select(column => column.Kind)
            );
            Assert.Equal(new[] { 0, 0, 2, 2, 0, 0, 0 }, preview.Columns.Select(column => column.IssueCellCount));

            Assert.Equal(XlsxCellValueKind.Blank, preview.Rows[1].Cells[0]!.SourceValue.Kind);
            Assert.Equal(new XlsxCellValue(XlsxCellValueKind.Text, ""), preview.Rows[1].Cells[1]!.SourceValue);
            Assert.Equal("#DIV/0!", preview.Rows[1].Cells[2]!.SourceValue.Value);
            Assert.Equal(XlsxCellValueKind.MissingFormulaResult, preview.Rows[2].Cells[2]!.SourceValue.Kind);
            Assert.Null(preview.Rows[2].Cells[0]);
            Assert.Equal("N/A", preview.Rows[1].Cells[6]!.SourceValue.Value);
            Assert.Equal("175", preview.Rows[2].Cells[6]!.SourceValue.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_ShouldPreserveTemporalSemanticsAndRejectIncompatibleKinds()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            var stylesheet = new Stylesheet(
                new CellFormats(
                    new CellFormat { NumberFormatId = 0 },
                    new CellFormat { NumberFormatId = 14 },
                    new CellFormat { NumberFormatId = 22 },
                    new CellFormat { NumberFormatId = 21 },
                    new CellFormat { NumberFormatId = 46 }
                )
            );

            CreateWorkbook(
                path,
                """
                <sheetData>
                    <row r="1">
                        <c r="A1" s="1"><v>45293</v></c>
                        <c r="B1" s="1"><v>45293</v></c>
                        <c r="C1" s="3"><v>0.5</v></c>
                        <c r="D1" s="4"><v>1.5</v></c>
                        <c r="E1" t="d"><v>2024-01-02T12:30:00Z</v></c>
                        <c r="F1" s="4"><v>1.5</v></c>
                        <c r="G1" t="d"><v>2024-01-02T12:30:00Z</v></c>
                        <c r="H1" s="1"><v>60</v></c>
                        <c r="I1" s="3"><v>1.5</v></c>
                    </row>
                    <row r="2">
                        <c r="A2" s="1"><v>45294</v></c>
                        <c r="B2" s="2"><v>45293.5</v></c>
                        <c r="C2" s="3"><v>0.25</v></c>
                        <c r="D2" s="4"><v>0.5</v></c>
                        <c r="E2" t="d"><v>2024-01-02T12:30:00+00:00</v></c>
                        <c r="F2"><v>12</v></c>
                        <c r="G2" s="2"><v>45293.5</v></c>
                        <c r="H2" s="1"><v>45293</v></c>
                        <c r="I2" s="3"><v>0.5</v></c>
                    </row>
                </sheetData>
                """,
                stylesheet
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 2, 1, 9),
                false
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                2,
                CancellationToken.None
            );

            Assert.Equal(
                new[] { "DATE", "TIMESTAMP", "TIME", "BIGINT", "TIMESTAMPTZ", "VARCHAR", "VARCHAR", "DATE", "TIME" },
                preview.Columns.Select(column => column.Definition.Type)
            );
            Assert.Equal(XlsxPreviewColumnKind.Duration, preview.Columns[3].Kind);
            Assert.Equal(XlsxPreviewColumnKind.Mixed, preview.Columns[5].Kind);
            Assert.Equal(XlsxPreviewColumnKind.Mixed, preview.Columns[6].Kind);
            Assert.Equal(new[] { 0, 0, 0, 0, 0, 0, 0, 1, 1 }, preview.Columns.Select(column => column.IssueCellCount));
            Assert.Equal("129600000000", preview.Rows[0].Cells[3]!.TemporalValue?.CandidateValue);
            Assert.Equal("60", preview.Rows[0].Cells[7]!.SourceValue.Value);
            Assert.Equal("1.5", preview.Rows[0].Cells[8]!.SourceValue.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_ShouldCountHeaderOutsideDataRowLimit()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            var rows = string.Concat(Enumerable.Range(2, 100).Select(row =>
                $"<row r=\"{row}\"><c r=\"A{row}\"><v>{row}</v></c></row>"));

            CreateWorkbook(
                path,
                $"""
                 <sheetData>
                     <row r="1"><c r="A1" t="inlineStr"><is><t>Price</t></is></c></row>
                     {rows}
                     <row r="102"><c r="A102" t="inlineStr"><is><t>late text</t></is></c></row>
                 </sheetData>
                 """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 102, 1, 1),
                true
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                XlsxWorksheetPreviewReader.MaxPreviewRows,
                CancellationToken.None
            );

            Assert.Equal(Enumerable.Range(2, 100), preview.Rows.Select(row => row.Row));
            Assert.Equal("BIGINT", Assert.Single(preview.Columns).Definition.Type);
            Assert.Equal(1, Assert.IsType<XlsxInterpretedRow>(preview.Header).Row);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_ShouldAllowHeaderOnlyRange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            CreateWorkbook(
                path,
                """
                <sheetData>
                    <row r="1"><c r="A1" t="inlineStr"><is><t>Price</t></is></c></row>
                </sheetData>
                """
            );

            var configuration = new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(1, 1, 1, 1),
                true
            );

            var preview = new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
                path,
                configuration,
                100,
                CancellationToken.None
            );

            Assert.Empty(preview.Rows);
            Assert.Null(preview.SuggestedHasHeader);
            var column = Assert.Single(preview.Columns);
            Assert.Equal("Price", column.Definition.Name);
            Assert.Equal("VARCHAR", column.Definition.Type);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void Read_ShouldRejectInvalidDataRowLimit(int maxDataRows)
    {
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1, 5, 1, 1),
            false
        );

        Assert.Throws<ArgumentOutOfRangeException>(() => new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
            Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx"),
            configuration,
            maxDataRows,
            CancellationToken.None
        ));
    }

    [Fact]
    public void Read_ShouldRespectCancellationBeforeOpeningFile()
    {
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1, 5, 1, 1),
            false
        );

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => new XlsxWorksheetPreviewReader(new XlsxWorkbookReader()).Read(
            Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx"),
            configuration,
            100,
            cts.Token
        ));
    }

    private static void CreateWorkbook(
        string path,
        string worksheetContent,
        Stylesheet? stylesheet = null)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);

        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook();

        if (stylesheet is not null)
        {
            var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
            stylesPart.Stylesheet = stylesheet;
            stylesPart.Stylesheet.Save();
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
