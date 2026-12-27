using System.Text;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxWorkbookReaderCellTests : IDisposable
{
    private readonly XlsxWorkbookReader _reader = new();

    private readonly string _directory = Directory.CreateTempSubdirectory("aperture-xlsx-").FullName;

    [Fact]
    public void ReadCells_ShouldReadOnlySelectedWorksheetAndRange()
    {
        var path = CreateWorkbook(
            ("Other", """
                <sheetData>
                    <row r="2"><c r="B2"><v>999</v></c></row>
                </sheetData>
                """),
            ("Sales", """
                <sheetData>
                    <row r="1"><c r="B1"><v>1</v></c></row>
                    <row r="2">
                        <c r="A2"><v>2</v></c>
                        <c r="B2"><v>10</v></c>
                        <c r="D2"><v>120</v></c>
                    </row>
                    <row r="3"><c r="C3"><v>50</v></c></row>
                    <row r="5">
                        <c r="B5"><v>20</v></c>
                        <c r="D5"><v>80</v></c>
                    </row>
                    <row r="6"><c r="B6"><v>200</v></c></row>
                </sheetData>
                """));

        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(2, 5, 2, 4),
            false
        );

        var cells = _reader.ReadCells(
            path,
            configuration,
            CancellationToken.None
        )
        .ToArray();

        Assert.Equal(
            [
                (2, 2, "10"),
                (2, 4, "120"),
                (3, 3, "50"),
                (5, 2, "20"),
                (5, 4, "80")
            ],
            cells.Select(cell => (cell.Row, cell.Column, cell.Cell.CellValue?.Text)));
    }

    [Fact]
    public void ReadCells_ShouldInferMissingReferences()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData>
                <row>
                    <c><v>10</v></c>
                    <c r="C1"><v>20</v></c>
                    <c><v>30</v></c>
                </row>
                <row r="4"/>
                <row>
                    <c><v>40</v></c>
                    <c r="B5"><v>50</v></c>
                </row>
            </sheetData>
            """));

        var cells = _reader.ReadCells(
            path,
            CreateConfiguration(),
            CancellationToken.None
        )
        .ToArray();

        Assert.Equal(
            [
                (1, 1),
                (1, 3),
                (1, 4),
                (5, 1),
                (5, 2)
            ],
            cells.Select(cell => (cell.Row, cell.Column)));
    }

    [Fact]
    public void ReadCells_ShouldSupportMaximumCoordinates()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData>
                <row r="1048576">
                    <c r="XFD1048576"><v>42</v></c>
                </row>
            </sheetData>
            """));

        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(1048576, 1048576, 16384, 16384),
            false);

        var cell = Assert.Single(_reader.ReadCells(
            path,
            configuration,
            CancellationToken.None)
        );

        Assert.Equal(1048576, cell.Row);
        Assert.Equal(16384, cell.Column);
        Assert.Equal("42", cell.Cell.CellValue?.Text);
    }

    [Theory]
    [InlineData("<row r=\"0\"/>")]
    [InlineData("<row r=\"1048577\"/>")]
    [InlineData("<row r=\"abc\"/>")]
    [InlineData("<row r=\"-1\"/>")]
    [InlineData("<row r=\"4294967296\"/>")]
    [InlineData("<row r=\"2\"/><row r=\"1\"/>")]
    [InlineData("<row r=\"2\"/><row r=\"2\"/>")]
    [InlineData("<row r=\"1\"><c r=\"A2\"/></row>")]
    [InlineData("<row r=\"1\"><c r=\"A1\"/><c r=\"A1\"/></row>")]
    [InlineData("<row r=\"1\"><c r=\"B1\"/><c r=\"A1\"/></row>")]
    [InlineData("<row r=\"1\"><c r=\"XFE1\"/></row>")]
    [InlineData("<row r=\"1\"><c r=\"XFD1\"/><c/></row>")]
    [InlineData("<row r=\"1048576\"/><row/>")]
    public void ReadCells_ShouldRejectInvalidCoordinates(string rows)
    {
        var path = CreateWorkbook(("Sales", $"<sheetData>{rows}</sheetData>"));

        Assert.Throws<InvalidDataException>(() =>
        {
            _ = _reader.ReadCells(
                path,
                CreateConfiguration(),
                CancellationToken.None).ToArray();
        });
    }

    [Fact]
    public void ReadCells_ShouldSupportEmptyWorksheet()
    {
        var path = CreateWorkbook(("Sales", "<sheetData/>"));

        Assert.Empty(_reader.ReadCells(
            path,
            CreateConfiguration(),
            CancellationToken.None)
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("<sheetData/><sheetData/>")]
    public void ReadCells_ShouldRejectInvalidSheetData(string content)
    {
        var path = CreateWorkbook(("Sales", content));

        Assert.Throws<InvalidDataException>(() =>
        {
            _ = _reader.ReadCells(
                path,
                CreateConfiguration(),
                CancellationToken.None).ToArray();
        });
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("sales")]
    public void ReadCells_ShouldRequireExactWorksheetName(string sheetName)
    {
        var path = CreateWorkbook(("Sales", "<sheetData/>"));

        Assert.Throws<InvalidDataException>(() =>
        {
            _ = _reader.ReadCells(
                path,
                CreateConfiguration(sheetName),
                CancellationToken.None).ToArray();
        });
    }

    [Theory]
    [InlineData("Sales")]
    [InlineData("sales")]
    public void ReadCells_ShouldRejectDuplicateWorksheetNames(string secondName)
    {
        var path = CreateWorkbook(
            ("Sales", "<sheetData/>"),
            (secondName, "<sheetData/>")
        );

        Assert.Throws<InvalidDataException>(() =>
        {
            _ = _reader.ReadCells(
                path,
                CreateConfiguration(),
                CancellationToken.None).ToArray();
        });
    }

    [Fact]
    public void ReadCells_ShouldRespectCancellationDuringEnumeration()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData>
                <row r="1">
                    <c r="A1"><v>10</v></c>
                    <c r="B1"><v>20</v></c>
                </row>
            </sheetData>
            """));

        using var cancellation = new CancellationTokenSource();

        using var enumerator = _reader.ReadCells(
            path,
            CreateConfiguration(),
            cancellation.Token
        )
        .GetEnumerator();

        Assert.True(enumerator.MoveNext());

        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
        {
            enumerator.MoveNext();
        });
    }

    [Fact]
    public void StreamedCells_ShouldMatchSdkValuesAndIgnoreNestedElements()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData>
                <row r="1">
                    <c r="A1" t="inlineStr"><is><r><t xml:space="preserve"> a </t></r><r><t>_x0042_</t></r><rPh sb="0" eb="1"><t>ignored</t></rPh></is></c>
                    <c r="B1" t="str"><v/></c>
                    <c r="C1"><v/></c>
                    <c r="D1"><f>A1</f></c>
                    <c r="E1" t="e"><f>1/0</f><v>#DIV/0!</v></c>
                    <c r="F1"><v>42</v><extLst><ext uri="test"><v>99</v></ext></extLst></c>
                    <c r="G1"><v>123456789012345678901234567890123456.78</v></c>
                </row>
                <row r="2"/><row><c><v>7</v></c></row>
            </sheetData>
            """));
        var config = CreateConfiguration();
        var raw = _reader.ReadCells(path, config, CancellationToken.None).ToArray();
        var interpreted = _reader.ReadInterpretedCells(path, config, CancellationToken.None).ToArray();

        Assert.Equal(8, interpreted.Length);
        for (var index = 0; index < raw.Length; index++)
        {
            var cell = raw[index];
            var actual = interpreted[index];
            Assert.Equal((cell.Row, cell.Column), (actual.Row, actual.Column));
            Assert.Equal(cell.Cell.CellFormula is not null, actual.HasFormula);
            Assert.Equal(XlsxCellValueReader.Read(cell.Cell, []), actual.SourceValue);
        }

        Assert.Equal(" a B", interpreted[0].SourceValue.Value);
        Assert.Equal(string.Empty, interpreted[1].SourceValue.Value);
        Assert.Null(interpreted[2].SourceValue.Value);
        Assert.Equal("42", interpreted[5].SourceValue.Value);
        Assert.Equal((3, 1), (interpreted[7].Row, interpreted[7].Column));
    }

    [Fact]
    public void StreamedCells_ShouldRejectOutOfRangeCoordinatesOutsideSelection()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData><row r="1"><c r="A1"><v>1</v></c><c r="XFE1"/></row></sheetData>
            """));
        Assert.Throws<InvalidDataException>(() =>
            _reader.ReadInterpretedCells(path, CreateConfiguration(), CancellationToken.None).ToArray());
    }

    private static XlsxImportConfiguration CreateConfiguration(string sheetName = "Sales")
    {
        return new XlsxImportConfiguration(
            sheetName,
            new XlsxCellRange(1, 100, 1, 10),
            false
        );
    }

    private string CreateWorkbook(params (string Name, string Content)[] worksheets)
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.xlsx");

        using var document = SpreadsheetDocument.Create(
            path,
            SpreadsheetDocumentType.Workbook
        );

        var workbookPart = document.AddWorkbookPart();

        var sheets = new Sheets();
        workbookPart.Workbook = new Workbook(sheets);

        for (var i = 0; i < worksheets.Length; i++)
        {
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();

            var xml = $"""
               <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                   {worksheets[i].Content}
               </worksheet>
               """;

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));

            worksheetPart.FeedData(stream);

            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = (uint)(i + 1),
                Name = worksheets[i].Name
            });
        }

        workbookPart.Workbook.Save();

        return path;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
