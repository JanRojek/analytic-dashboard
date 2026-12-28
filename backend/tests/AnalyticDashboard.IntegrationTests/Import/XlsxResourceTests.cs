using System.Text;
using System.Xml;

using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxResourceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Range_ShouldExcludeOnlyTheSelectedHeader()
    {
        var limits = new XlsxResourceOptions();
        var range = new XlsxCellRange(4, 160004, 3, 202);
        limits.CheckRange(new XlsxImportConfiguration("Sales", range, true));
        Assert.Throws<ImportResourceLimitException>(() =>
            limits.CheckRange(new XlsxImportConfiguration("Sales", range, false)));
        limits.CheckRange(new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 100000, 1, 200), false));
    }

    [Theory]
    [InlineData(2, 4, true)]
    [InlineData(1, 4, false)]
    [InlineData(2, 3, false)]
    public void SharedStrings_ShouldCountActualItemsAndDecodedUnits(int count, long units, bool accepted)
    {
        using var buffer = new MemoryStream();
        using var document = SpreadsheetDocument.Create(buffer, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook);
        var part = document.AddWorkbookPart().AddNewPart<SharedStringTablePart>();
        using var data = new MemoryStream(Encoding.UTF8.GetBytes("""
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" uniqueCount="1">
              <si><t>😀</t></si>
              <si><r><t>a</t></r><r><t>_x0042_</t></r><rPh><t>ignored</t></rPh></si>
            </sst>
            """));
        part.FeedData(data);
        var limits = new XlsxResourceOptions { MaxSharedStrings = count, MaxSharedStringUnits = units };
        if (accepted)
        {
            Assert.Equal(new[] { "😀", "aB" }, XlsxCellValueReader.ReadSharedStrings(part, limits, "Sales", Token));
        }
        else
        {
            Assert.Throws<ImportResourceLimitException>(() =>
                XlsxCellValueReader.ReadSharedStrings(part, limits, "Sales", Token));
        }
    }

    [Theory]
    [InlineData(32767, true)]
    [InlineData(32768, false)]
    public void CellText_ShouldCountDecodedUnitsAcrossChunks(int length, bool accepted)
    {
        var raw = new string('a', length - 2) + "_xD83D__xDE00_";
        using var reader = XmlReader.Create(new StringReader($"<t>{raw}</t>"));
        reader.MoveToContent();
        var limits = new XlsxResourceOptions();
        if (accepted)
        {
            Assert.Equal(length, XlsxCellValueReader.ReadValue(reader, limits, "Sales", true, Token).Length);
        }
        else
        {
            Assert.Throws<ImportResourceLimitException>(() =>
                XlsxCellValueReader.ReadValue(reader, limits, "Sales", true, Token));
        }
    }

    [Fact]
    public async Task PreparedValues_ShouldShareTheSameLimitAcrossValidationAndWriting()
    {
        var dir = Directory.CreateTempSubdirectory("aperture-xlsx-budget-");
        try
        {
            var path = Path.Combine(dir.FullName, "source.xlsx");
            var result = Path.Combine(dir.FullName, "output.parquet");
            using (var document = SpreadsheetDocument.Create(path, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
            {
                var workbook = document.AddWorkbookPart();
                var part = workbook.AddNewPart<WorksheetPart>();
                workbook.Workbook = new Workbook(new Sheets(new Sheet
                {
                    Name = "Sales", SheetId = 1, Id = workbook.GetIdOfPart(part)
                }));
                part.Worksheet = new Worksheet(new SheetData(
                    new Row(new Cell { CellReference = "A1", DataType = CellValues.String, CellValue = new CellValue("header") }) { RowIndex = 1 },
                    new Row(new Cell { CellReference = "A2", DataType = CellValues.String, CellValue = new CellValue("é") }) { RowIndex = 2 },
                    new Row(new Cell { CellReference = "A3", DataType = CellValues.String, CellValue = new CellValue("é") }) { RowIndex = 3 }));
            }

            var config = new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 4, 1, 1), true);
            var plan = new XlsxImportPlan(config, [new("Value", "VARCHAR")],
                manualCorrections: [new(3, 1, null), new(4, 1, "😀")]);
            var limits = new XlsxResourceOptions { MaxExpandedTextBytes = 6 };
            var reader = new XlsxWorkbookReader(Options.Create(limits));
            var validator = new XlsxWorkbookValidator(reader, NullLogger<XlsxWorkbookValidator>.Instance);
            var summary = validator.Validate(path, plan, Token);
            Assert.NotNull(summary.SourceSha256);
            var validated = plan.WithValidation(3, summary.SourceSha256);
            limits.MaxExpandedTextBytes = 5;
            Assert.Throws<ImportResourceLimitException>(() => validator.Validate(path, plan, Token));

            var writer = new XlsxParquetWriter(reader, Options.Create(new ImportJobOptions()),
                NullLogger<XlsxParquetWriter>.Instance);
            await Assert.ThrowsAsync<ImportResourceLimitException>(() => writer.WriteAsync(path, result, validated, Token));
            Assert.False(File.Exists(result));
            Assert.Empty(dir.EnumerateDirectories());
            Assert.Single(dir.EnumerateFiles());

            var storage = new LocalFileStorage(dir.FullName);
            var key = $"datasets/{Guid.NewGuid():N}/source.xlsx";
            await using var input = File.OpenRead(path);
            await storage.SaveAsync(key, input, Token);
            var importer = new DuckDbXlsxImporter(storage, writer, Options.Create(new ImportJobOptions()),
                TimeProvider.System, NullLogger<DuckDbXlsxImporter>.Instance);
            var failure = await Assert.ThrowsAsync<PermanentImportException>(() =>
                importer.ImportAsync(key, "output", validated, Token));
            Assert.Equal("xlsx_resource_limit", failure.DiagnosticCode);
            Assert.Contains("UTF-8", failure.Message);
            Assert.Empty(dir.EnumerateFiles("*.parquet", SearchOption.AllDirectories));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
