using System.IO.Compression;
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

    [Fact]
    public void StreamedCells_ShouldIgnoreForeignSubtreesAndRespectSectionBoundaries()
    {
        var path = CreateWorkbook(("Sales", """
            <cols/>
            <x:payload xmlns:x="urn:foreign"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                mc:Ignorable="x">
                <col min="1" max="1" style="invalid"/>
            </x:payload>
            <sheetData xmlns:x="urn:foreign"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                mc:Ignorable="x">
                <row r="1">
                    <c><x:payload><v>99</v></x:payload><v>42</v></c>
                    <c><x:payload><f>2+2</f></x:payload></c>
                    <c t="inlineStr"><x:data><is><t>bad</t></is></x:data><is><t>ok</t></is></c>
                    <c t="inlineStr"><is><r/><x:data><t>bad</t></x:data><r><t>good</t></r></is></c>
                </row>
            </sheetData>
            <x:payload xmlns:x="urn:foreign"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                mc:Ignorable="x">
                <row r="2"><c><v>88</v></c></row>
            </x:payload>
            """));
        var config = CreateConfiguration();
        var raw = _reader.ReadCells(path, config, CancellationToken.None).ToArray();
        var cells = _reader.ReadInterpretedCells(path, config, CancellationToken.None).ToArray();

        Assert.Equal(4, cells.Length);
        Assert.Equal(raw.Select(c => XlsxCellValueReader.Read(c.Cell, [])), cells.Select(c => c.SourceValue));
        Assert.Equal("42", cells[0].SourceValue.Value);
        Assert.Equal(XlsxNumberFormatIssue.None, cells[0].NumberFormat?.Issue);
        Assert.False(cells[1].HasFormula);
        Assert.Equal("ok", cells[2].SourceValue.Value);
        Assert.Equal("good", cells[3].SourceValue.Value);
        Assert.Equal(new XlsxCellRange(1, 1, 1, 4), _reader.DetectUsedRange(path, "Sales", CancellationToken.None));
    }

    [Fact]
    public void StreamedCells_ShouldChooseOneCompatibleBranchAtEachLevel()
    {
        var path = CreateWorkbook(("Sales", """
            <mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                                 xmlns:x="urn:foreign" xmlns:s="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                <mc:Choice Requires="x"><sheetData><row><c><v>99</v></c></row></sheetData></mc:Choice>
                <mc:Fallback>
                    <sheetData><row>
                        <c><mc:AlternateContent>
                            <mc:Choice Requires="x"><v>99</v></mc:Choice>
                            <mc:Choice Requires="s"><v>42</v></mc:Choice>
                            <mc:Fallback><v>10</v></mc:Fallback>
                        </mc:AlternateContent></c>
                        <c t="inlineStr"><is><mc:AlternateContent>
                            <mc:Choice Requires="x"><t>bad</t></mc:Choice>
                            <mc:Fallback><t>ok</t></mc:Fallback>
                        </mc:AlternateContent></is></c>
                    </row></sheetData>
                </mc:Fallback>
            </mc:AlternateContent>
            """));
        var cells = _reader.ReadInterpretedCells(path, CreateConfiguration(), CancellationToken.None).ToArray();
        Assert.Equal(new[] { "42", "ok" }, cells.Select(c => c.SourceValue.Value));
    }

    [Fact]
    public void StreamedCells_ShouldReadStrictSpreadsheetNamespaces()
    {
        var path = CreateWorkbook(("Sales", """
            <cols><col min="1" max="2"/></cols>
            <sheetData><row>
                <c t="inlineStr"><is><r><t>Strict</t></r></is></c>
                <c t="b"><v>1</v></c>
                <c t="d"><v>2024-01-02</v></c>
            </row></sheetData>
            """));
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            foreach (var entry in archive.Entries.ToArray())
            {
                var name = entry.FullName;
                if (!name.EndsWith(".xml", StringComparison.Ordinal) && !name.EndsWith(".rels", StringComparison.Ordinal))
                {
                    continue;
                }

                string xml;
                using (var input = new StreamReader(entry.Open()))
                {
                    xml = input.ReadToEnd();
                }

                entry.Delete();
                using var output = new StreamWriter(archive.CreateEntry(name).Open());
                output.Write(xml
                    .Replace("http://schemas.openxmlformats.org/spreadsheetml/2006/main",
                        "http://purl.oclc.org/ooxml/spreadsheetml/main", StringComparison.Ordinal)
                    .Replace("http://schemas.openxmlformats.org/officeDocument/2006/relationships",
                        "http://purl.oclc.org/ooxml/officeDocument/relationships", StringComparison.Ordinal));
            }
        }

        var cells = _reader.ReadInterpretedCells(path, CreateConfiguration(), CancellationToken.None).ToArray();
        Assert.Equal(new[] { "Strict", "true", "2024-01-02" }, cells.Select(c => c.SourceValue.Value));
        Assert.Equal(new XlsxCellRange(1, 1, 1, 3), _reader.DetectUsedRange(path, "Sales", CancellationToken.None));
    }

    [Fact]
    public void ReadInterpretedCells_ShouldAllowUnusedProcessContent()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:ext="urn:aperture:test"
                mc:Ignorable="ext"
                mc:ProcessContent="ext:required">
                <row r="1">
                    <ext:ignored>
                        <c r="A1"><v>99</v></c>
                    </ext:ignored>
                    <c r="A1"><v>42</v></c>
                </row>
            </sheetData>
            """));

        var cell = Assert.Single(_reader.ReadInterpretedCells(
            path, CreateConfiguration(), CancellationToken.None
        ));

        Assert.Equal("42", cell.SourceValue.Value);
    }

    [Fact]
    public void ReadInterpretedCells_ShouldRejectRequiredProcessContent()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:ext="urn:aperture:test"
                xmlns:alias="urn:aperture:test"
                mc:Ignorable="ext"
                mc:ProcessContent="ext:required">
                <alias:required>
                    <row r="1">
                        <c r="A1"><v>42</v></c>
                    </row>
                </alias:required>
            </sheetData>
            """));

        var exception = Assert.Throws<InvalidDataException>(() =>
            _reader.ReadInterpretedCells(
                path, CreateConfiguration(), CancellationToken.None
            ).ToArray());

        Assert.Contains("mc:ProcessContent", exception.Message);
    }

    [Fact]
    public void ReadInterpretedCells_ShouldRejectUnknownRequiredNamespace()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:ext="urn:aperture:test"
                mc:MustUnderstand="ext">
                <row r="1">
                    <c r="A1"><v>42</v></c>
                </row>
            </sheetData>
            """));

        Assert.Throws<InvalidDataException>(() =>
            _reader.ReadInterpretedCells(
                path, CreateConfiguration(), CancellationToken.None
            ).ToArray());
    }

    [Fact]
    public void ReadInterpretedCells_ShouldRejectNonIgnorableForeignElement()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData>
                <row r="1">
                    <x:payload xmlns:x="urn:foreign">
                        <c r="A1"><v>99</v></c>
                    </x:payload>
                    <c r="A1"><v>42</v></c>
                </row>
            </sheetData>
            """));

        var exception = Assert.Throws<InvalidDataException>(() =>
            _reader.ReadInterpretedCells(
                path, CreateConfiguration(), CancellationToken.None
            ).ToArray());

        Assert.Contains("urn:foreign", exception.Message);
    }

    [Fact]
    public void ReadInterpretedCells_ShouldNotInheritMarkupFromSiblingRow()
    {
        var path = CreateWorkbook(("Sales", """
            <sheetData xmlns:x="urn:foreign"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">
                <row r="1" mc:Ignorable="x">
                    <x:payload/>
                    <c r="A1"><v>42</v></c>
                </row>
                <row r="2">
                    <x:payload/>
                    <c r="A2"><v>99</v></c>
                </row>
            </sheetData>
            """));

        using var cells = _reader.ReadInterpretedCells(
            path, CreateConfiguration(), CancellationToken.None
        ).GetEnumerator();

        Assert.True(cells.MoveNext());
        Assert.Equal("42", cells.Current.SourceValue.Value);

        Assert.Throws<InvalidDataException>(() =>
        {
            cells.MoveNext();
        });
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
