using System.Text;

using AnalyticDashboard.Infrastructure.Services.Import;

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxCellValueReaderTests
{
    [Theory]
    [InlineData("", "", XlsxCellValueKind.Blank, null)]
    [InlineData("", "<v/>", XlsxCellValueKind.Blank, null)]
    [InlineData("", "<v>123.4500</v>", XlsxCellValueKind.Number, "123.4500")]
    [InlineData("t=\"n\"", "<v>-1.2E+10</v>", XlsxCellValueKind.Number, "-1.2E+10")]
    [InlineData("t=\"b\"", "<v>1</v>", XlsxCellValueKind.Boolean, "true")]
    [InlineData("t=\"b\"", "<v>0</v>", XlsxCellValueKind.Boolean, "false")]
    [InlineData("t=\"str\"", "<v/>", XlsxCellValueKind.Text, "")]
    [InlineData("t=\"str\"", "<v>Hello</v>", XlsxCellValueKind.Text, "Hello")]
    [InlineData("t=\"inlineStr\"", "<is><t/></is>", XlsxCellValueKind.Text, "")]
    [InlineData("t=\"inlineStr\"", "<is><t>Hello</t></is>", XlsxCellValueKind.Text, "Hello")]
    [InlineData("t=\"e\"", "<v>#DIV/0!</v>", XlsxCellValueKind.Error, "#DIV/0!")]
    [InlineData("t=\"d\"", "<v>2024-01-02T10:30:00</v>", XlsxCellValueKind.IsoDate, "2024-01-02T10:30:00")]
    public void Read_ShouldInterpretCellValue(
        string attributes,
        string content,
        XlsxCellValueKind expectedKind,
        string? expectedValue)
    {
        var cell = CreateCell(attributes, content);

        var result = XlsxCellValueReader.Read(
            cell,
            Array.Empty<string>()
        );

        Assert.Equal(expectedKind, result.Kind);
        Assert.Equal(expectedValue, result.Value);
    }

    [Theory]
    [InlineData("", "<f>1+2</f><v>3</v>", XlsxCellValueKind.Number, "3")]
    [InlineData("", "<f>1+2</f>", XlsxCellValueKind.MissingFormulaResult, null)]
    [InlineData("", "<f>1+2</f><v/>", XlsxCellValueKind.MissingFormulaResult, null)]
    [InlineData("t=\"str\"", "<f>\"\"</f><v/>", XlsxCellValueKind.Text, "")]
    [InlineData("t=\"str\"", "<f>\"\"</f>", XlsxCellValueKind.MissingFormulaResult, null)]
    [InlineData("t=\"e\"", "<f>1/0</f><v>#DIV/0!</v>", XlsxCellValueKind.Error, "#DIV/0!")]
    public void Read_ShouldUseCachedFormulaResults(
        string attributes,
        string content,
        XlsxCellValueKind expectedKind,
        string? expectedValue)
    {
        var result = XlsxCellValueReader.Read(
            CreateCell(attributes, content),
            Array.Empty<string>()
        );

        Assert.Equal(expectedKind, result.Kind);
        Assert.Equal(expectedValue, result.Value);

        Assert.Equal(
            expectedKind is XlsxCellValueKind.Error or XlsxCellValueKind.MissingFormulaResult,
            result.HasIssue
        );
    }

    [Theory]
    [InlineData("t=\"n\"", "<v>abc</v>")]
    [InlineData("t=\"n\"", "<v>NaN</v>")]
    [InlineData("t=\"n\"", "<v>Infinity</v>")]
    [InlineData("t=\"n\"", "<v>1E999</v>")]
    [InlineData("t=\"b\"", "<v>2</v>")]
    [InlineData("t=\"s\"", "<v>-1</v>")]
    [InlineData("t=\"s\"", "<v>999</v>")]
    [InlineData("t=\"unknown\"", "<v>1</v>")]
    [InlineData("t=\"inlineStr\"", "<v>1</v>")]
    public void Read_ShouldRejectInvalidCellValues(
        string attributes,
        string content)
    {
        var cell = CreateCell(attributes, content);

        Assert.Throws<InvalidDataException>(() => XlsxCellValueReader.Read(cell, new[] { "First" }));
    }

    [Theory]
    [InlineData("Hello_x000D_World", "Hello\rWorld")]
    [InlineData("_x005F_x000D_", "_x000D_")]
    [InlineData("A_x0000_B", "A\0B")]
    [InlineData("  Hello  ", "  Hello  ")]
    public void Read_ShouldPreserveEscapedText(
        string encoded,
        string expected)
    {
        var cell = new Cell
        {
            DataType = CellValues.String,
            CellValue = new CellValue(encoded)
        };

        var result = XlsxCellValueReader.Read(
            cell,
            Array.Empty<string>()
        );

        Assert.Equal(expected, result.Value);
    }

    [Fact]
    public void ReadSharedStrings_ShouldPreserveTextAndRichText()
    {
        using var stream = new MemoryStream();

        using var document = SpreadsheetDocument.Create(
            stream,
            SpreadsheetDocumentType.Workbook
        );

        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook(new Sheets());

        var sharedStringPart = workbookPart.AddNewPart<SharedStringTablePart>();

        var xml = """
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                <si><t>Hello</t></si>
                <si><t/></si>
                <si>
                    <r><t>Rich </t></r>
                    <r><t>text</t></r>
                    <rPh sb="0" eb="1"><t>Ignored</t></rPh>
                </si>
                <si><t>A_x000D_B</t></si>
            </sst>
            """;

        using var xmlStream = new MemoryStream(Encoding.UTF8.GetBytes(xml));

        sharedStringPart.FeedData(xmlStream);

        var strings = XlsxCellValueReader.ReadSharedStrings(
            sharedStringPart,
            CancellationToken.None
        );

        Assert.Equal(new[] { "Hello", "", "Rich text", "A\rB" }, strings);

        var cell = CreateCell("t=\"s\"", "<v>2</v>");

        var value = XlsxCellValueReader.Read(cell, strings);

        Assert.Equal(XlsxCellValueKind.Text, value.Kind);
        Assert.Equal("Rich text", value.Value);
    }

    private static Cell CreateCell(
        string attributes,
        string content)
    {
        return new Cell($"""
            <c xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" {attributes}>
                {content}
            </c>
            """);
    }
}
