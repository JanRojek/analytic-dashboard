using System.Globalization;
using System.Xml;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxWorkbookReader
{
    internal XlsxResourceOptions Resources { get; }

    public XlsxWorkbookReader() : this(Options.Create(new XlsxResourceOptions())) { }

    public XlsxWorkbookReader(IOptions<XlsxResourceOptions> resources)
    {
        Resources = resources.Value;
    }

    private static FileStream OpenSource(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return File.OpenRead(path);
    }

    private SpreadsheetDocument OpenWorkbook(
        Stream source,
        CancellationToken cancellationToken,
        out XlsxPackageGuard guard)
    {
        SpreadsheetDocument document;
        try
        {
            guard = XlsxPackageGuard.Validate(source, cancellationToken);

            document = SpreadsheetDocument.Open(
                source,
                false,
                new OpenSettings
                {
                    MaxCharactersInPart = XlsxPackageGuard.MaxCharactersInPart
                }
            );
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or FileFormatException or InvalidDataException)
        {
            throw new InvalidDataException("The file is not a valid Open XML spreadsheet.", ex);
        }

        try
        {
            if (document.DocumentType != SpreadsheetDocumentType.Workbook)
            {
                throw new InvalidDataException($"Unsupported spreadsheet type: {document.DocumentType}. " +
                    $"Only .xlsx is supported."
                );
            }

            if (document.WorkbookPart is { } workbook)
            {
                guard.CheckXml(workbook, metadataLimit: Resources.MaxMetadataPartBytes);
                if (workbook.SharedStringTablePart is { } strings)
                {
                    guard.CheckXml(strings);
                }

                if (workbook.WorkbookStylesPart is { } styles)
                {
                    guard.CheckXml(styles, metadataLimit: Resources.MaxMetadataPartBytes);
                }
            }

            return document;
        }
        catch
        {
            document.Dispose();

            throw;
        }
    }

    private static XlsxWorksheetVisibility MapVisibility(SheetStateValues state)
    {
        if (state == SheetStateValues.Visible)
        {
            return XlsxWorksheetVisibility.Visible;
        }

        if (state == SheetStateValues.Hidden)
        {
            return XlsxWorksheetVisibility.Hidden;
        }

        if (state == SheetStateValues.VeryHidden)
        {
            return XlsxWorksheetVisibility.VeryHidden;
        }

        throw new InvalidDataException($"Unsupported sheet state: {state}.");
    }

    public XlsxWorkbookMetadata ReadMetadata(string sourcePath, CancellationToken cancellationToken)
    {
        using var source = OpenSource(sourcePath, cancellationToken);
        using var document = OpenWorkbook(source, cancellationToken, out _);

        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("The file does not contain a workbook part.");

        var workbook = workbookPart.Workbook
            ?? throw new InvalidDataException("The workbook part does not contain a workbook definition.");

        var sheets = workbook.Sheets
            ?? throw new InvalidDataException("The workbook does not define any sheets.");

        List<XlsxWorksheetInfo> worksheets = [];
        HashSet<string> uniqueWorksheetNames = new(StringComparer.OrdinalIgnoreCase);

        foreach (var sheet in sheets.Elements<Sheet>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var worksheetName = sheet.Name?.Value;

            if (string.IsNullOrWhiteSpace(worksheetName))
            {
                throw new InvalidDataException("The workbook contains a sheet without a name.");
            }

            if (!uniqueWorksheetNames.Add(worksheetName))
            {
                throw new InvalidDataException($"Duplicate worksheet name '{worksheetName}'.");
            }

            var relationshipId = sheet.Id?.Value;

            if (string.IsNullOrWhiteSpace(relationshipId))
            {
                throw new InvalidDataException($"Sheet '{worksheetName}' has no relationship id.");
            }

            if (!workbookPart.TryGetPartById(relationshipId, out var part))
            {
                throw new InvalidDataException($"Sheet '{worksheetName}' points to a missing part.");
            }

            if (part is not WorksheetPart)
            {
                continue;
            }

            worksheets.Add(new XlsxWorksheetInfo(
                worksheetName,
                MapVisibility(sheet.State?.Value ?? SheetStateValues.Visible))
            );
        }

        var uses1904DateSystem = workbook.WorkbookProperties?.Date1904?.Value ?? false;

        return new XlsxWorkbookMetadata(worksheets.AsReadOnly(), uses1904DateSystem);
    }

    private static WorksheetPart GetWorksheetPart(
        WorkbookPart workbookPart,
        string sheetName)
    {
        var sheets = workbookPart.Workbook?.Sheets
            ?? throw new InvalidDataException("The workbook does not define any sheets.");

        var matches = sheets.Elements<Sheet>()
            .Where(sheet => string.Equals(
                sheet.Name?.Value,
                sheetName,
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();

        if (matches.Length > 1)
        {
            throw new InvalidDataException($"Duplicate worksheet name '{sheetName}'.");
        }

        if (matches.Length == 0
            || !string.Equals(matches[0].Name?.Value, sheetName, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Worksheet '{sheetName}' was not found.");
        }

        var relationshipId = matches[0].Id?.Value;

        if (string.IsNullOrWhiteSpace(relationshipId))
        {
            throw new InvalidDataException($"Worksheet '{sheetName}' has no relationship id.");
        }

        if (!workbookPart.TryGetPartById(relationshipId, out var part))
        {
            throw new InvalidDataException($"Sheet '{sheetName}' points to a missing part.");
        }

        if (part is not WorksheetPart worksheetPart)
        {
            throw new InvalidDataException($"Sheet '{sheetName}' is not a worksheet.");
        }

        return worksheetPart;
    }

    public XlsxCellRange? DetectUsedRange(
        string sourcePath,
        string sheetName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sheetName);

        using var source = OpenSource(sourcePath, cancellationToken);
        using var document = OpenWorkbook(source, cancellationToken, out var guard);

        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("The file does not contain a workbook part.");

        var worksheetPart = GetWorksheetPart(workbookPart, sheetName);
        guard.CheckXml(worksheetPart, sheetName);

        var worksheetRange = new XlsxCellRange(
            1,
            XlsxCellRange.MaxRows,
            1,
            XlsxCellRange.MaxColumns
        );

        var startRow = XlsxCellRange.MaxRows;
        var endRow = 0;
        var startColumn = XlsxCellRange.MaxColumns;
        var endColumn = 0;

        foreach (var cell in ReadCells(
            worksheetPart,
            sheetName,
            worksheetRange,
            stopAtRangeEnd: false,
            cancellationToken,
            materialize: false
        ))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (XlsxCellValueReader.IsBlank(cell.Type, cell.HasFormula, cell.Inline, cell.Value))
            {
                continue;
            }

            startRow = Math.Min(startRow, cell.Row);
            endRow = Math.Max(endRow, cell.Row);
            startColumn = Math.Min(startColumn, cell.Column);
            endColumn = Math.Max(endColumn, cell.Column);
        }

        cancellationToken.ThrowIfCancellationRequested();

        return endRow == 0
            ? null
            : new XlsxCellRange(startRow, endRow, startColumn, endColumn);
    }

    public IEnumerable<XlsxRawCell> ReadCells(
        string sourcePath,
        XlsxImportConfiguration configuration,
        CancellationToken cancellationToken)
    {
        using var source = OpenSource(sourcePath, cancellationToken);
        using var document = OpenWorkbook(source, cancellationToken, out var guard);

        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("The file does not contain a workbook part.");

        var worksheetPart = GetWorksheetPart(workbookPart, configuration.SheetName);
        guard.CheckXml(worksheetPart, configuration.SheetName);

        foreach (var cell in ReadCells(
            worksheetPart,
            configuration.SheetName,
            configuration.Range,
            stopAtRangeEnd: false,
            cancellationToken,
            materialize: true
        ))
        {
            yield return new XlsxRawCell(cell.Row, cell.Column, cell.Raw!)
            {
                RowStyleIndex = cell.RowStyleIndex,
                ColumnStyleIndex = cell.ColumnStyleIndex,
                ImplicitStyleIssue = cell.ImplicitStyleIssue
            };
        }
    }

    public IEnumerable<XlsxInterpretedCell> ReadInterpretedCells(
        string sourcePath,
        XlsxImportConfiguration configuration,
        CancellationToken cancellationToken)
    {
        return ReadInterpretedCells(
            sourcePath,
            configuration.SheetName,
            configuration.Range,
            stopAtRangeEnd: false,
            cancellationToken
        );
    }

    private IEnumerable<XlsxInterpretedCell> ReadInterpretedCells(
        string sourcePath,
        string sheetName,
        XlsxCellRange range,
        bool stopAtRangeEnd,
        CancellationToken cancellationToken)
    {
        using var source = OpenSource(sourcePath, cancellationToken);
        using var document = OpenWorkbook(source, cancellationToken, out var guard);

        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("The file does not contain a workbook part.");

        var worksheetPart = GetWorksheetPart(workbookPart, sheetName);
        guard.CheckXml(worksheetPart, sheetName);

        var workbook = workbookPart.Workbook
            ?? throw new InvalidDataException("The workbook part does not contain a workbook definition.");

        var uses1904DateSystem = workbook.WorkbookProperties?.Date1904?.Value ?? false;

        var sharedStrings = XlsxCellValueReader.ReadSharedStrings(
            workbookPart.SharedStringTablePart,
            Resources,
            sheetName,
            cancellationToken
        );

        cancellationToken.ThrowIfCancellationRequested();

        var styleResolver = new XlsxStyleResolver(
            workbookPart.WorkbookStylesPart?.Stylesheet
        );

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var cell in ReadCells(
            worksheetPart,
            sheetName,
            range,
            stopAtRangeEnd,
            cancellationToken,
            materialize: false
        ))
        {
            cancellationToken.ThrowIfCancellationRequested();

            yield return InterpretCell(
                cell,
                sharedStrings,
                styleResolver,
                uses1904DateSystem
            );
        }
    }

    public IEnumerable<XlsxInterpretedRow> ReadRows(
        string sourcePath,
        XlsxImportConfiguration configuration,
        CancellationToken cancellationToken)
    {
        return ReadRows(
            sourcePath,
            configuration.SheetName,
            configuration.Range,
            stopAtRangeEnd: false,
            cancellationToken
        );
    }

    public IEnumerable<XlsxInterpretedRow> ReadPreviewRows(
        string sourcePath,
        XlsxImportConfiguration configuration,
        int maxRows,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);

        var range = configuration.Range;
        var rowCount = Math.Min(maxRows, range.RowCount);

        var previewRange = new XlsxCellRange(
            range.StartRow,
            range.StartRow + rowCount - 1,
            range.StartColumn,
            range.EndColumn
        );

        return ReadRows(
            sourcePath,
            configuration.SheetName,
            previewRange,
            stopAtRangeEnd: true,
            cancellationToken
        );
    }

    private IEnumerable<XlsxInterpretedRow> ReadRows(
        string sourcePath,
        string sheetName,
        XlsxCellRange range,
        bool stopAtRangeEnd,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var emptyCells = Array.AsReadOnly(new XlsxInterpretedCell?[range.ColumnCount]);

        using var cells = ReadInterpretedCells(
            sourcePath,
            sheetName,
            range,
            stopAtRangeEnd,
            cancellationToken
        ).GetEnumerator();

        var hasCell = cells.MoveNext();

        for (var rowIndex = range.StartRow; rowIndex <= range.EndRow; rowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var rowCells = emptyCells;

            if (hasCell && cells.Current.Row == rowIndex)
            {
                var values = new XlsxInterpretedCell?[range.ColumnCount];

                do
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var cell = cells.Current;
                    values[cell.Column - range.StartColumn] = cell;

                    hasCell = cells.MoveNext();
                }
                while (hasCell && cells.Current.Row == rowIndex);

                rowCells = Array.AsReadOnly(values);
            }

            cancellationToken.ThrowIfCancellationRequested();

            yield return new XlsxInterpretedRow(
                rowIndex,
                range.StartColumn,
                rowCells
            );
        }
    }

    private static XlsxInterpretedCell InterpretCell(
        WorksheetCell rawCell,
        IReadOnlyList<string> sharedStrings,
        XlsxStyleResolver styleResolver,
        bool uses1904DateSystem)
    {
        var sourceValue = XlsxCellValueReader.Read(
            rawCell.Type, rawCell.HasFormula, rawCell.Inline, rawCell.Value, sharedStrings);

        XlsxNumberFormatClassification? numberFormat = null;
        XlsxTemporalConversionResult? temporalValue = null;

        if (sourceValue.Kind == XlsxCellValueKind.IsoDate)
        {
            temporalValue = XlsxIsoDateConverter.Convert(sourceValue.Value!);
        }
        else if (sourceValue.Kind == XlsxCellValueKind.Number)
        {
            var rawValue = sourceValue.Value!;

            var explicitStyleIndex = ReadStyleIndex(
                rawCell.Style,
                out var styleIssue
            );

            if (styleIssue == XlsxNumberFormatIssue.None && explicitStyleIndex is null)
            {
                styleIssue = rawCell.ImplicitStyleIssue;
            }

            var classification = styleIssue == XlsxNumberFormatIssue.None
                ? styleResolver.Classify(
                    explicitStyleIndex,
                    rawValue,
                    rawCell.RowStyleIndex,
                    rawCell.ColumnStyleIndex)
                : new XlsxNumberFormatClassification(
                    XlsxNumberFormatKind.Unknown,
                    styleIssue);

            numberFormat = classification;

            if (classification.Issue == XlsxNumberFormatIssue.None
                && classification.Kind is (
                    XlsxNumberFormatKind.Date
                    or XlsxNumberFormatKind.DateTime
                    or XlsxNumberFormatKind.Time
                    or XlsxNumberFormatKind.Duration))
            {
                temporalValue = XlsxTemporalValueConverter.Convert(
                    rawValue,
                    classification.Kind,
                    uses1904DateSystem
                );
            }
        }

        return new XlsxInterpretedCell(
            rawCell.Row,
            rawCell.Column,
            sourceValue,
            rawCell.HasFormula,
            numberFormat,
            temporalValue
        );
    }

    private readonly record struct WorksheetCell(
        int Row,
        int Column,
        Cell? Raw,
        string Type,
        string? Value,
        bool HasFormula,
        string? Inline,
        string? Style,
        uint? RowStyleIndex,
        uint? ColumnStyleIndex,
        XlsxNumberFormatIssue ImplicitStyleIssue);

    private IEnumerable<WorksheetCell> ReadCells(
        WorksheetPart worksheetPart,
        string sheetName,
        XlsxCellRange range,
        bool stopAtRangeEnd,
        CancellationToken cancellationToken,
        bool materialize)
    {
        using var stream = worksheetPart.GetStream(FileMode.Open, FileAccess.Read);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = XlsxPackageGuard.MaxWorksheetCharacters
        });
        reader.MoveToContent();
        var ns = reader.NamespaceURI;
        if (reader.LocalName != "worksheet"
            || ns is not ("http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                or "http://purl.oclc.org/ooxml/spreadsheetml/main"))
        {
            throw new InvalidDataException("Invalid worksheet.");
        }

        var worksheetScope = XlsxMarkupScope
            .ForWorksheet(worksheetPart.Uri.OriginalString)
            .Enter(reader, ns);

        var columnStyles = new ColumnStyle[range.ColumnCount];
        var previousRowIndex = 0;
        var foundSheetData = false;

        foreach (var (element, elementScope) in
            XlsxMarkupReader.Children(reader, cancellationToken, worksheetScope))
        {
            if (element == "cols")
            {
                if (foundSheetData)
                {
                    throw new InvalidDataException("Column definitions must precede sheetData.");
                }

                foreach (var (column, _) in XlsxMarkupReader.Children(reader, cancellationToken, elementScope))
                {
                    if (column == "col")
                    {
                        ReadColumnStyle(reader, range, columnStyles);
                    }

                    reader.Skip();
                }

                continue;
            }

            if (element != "sheetData")
            {
                reader.Skip();
                continue;
            }

            if (foundSheetData)
            {
                throw new InvalidDataException("Duplicate SheetData element.");
            }

            foundSheetData = true;
            foreach (var (row, rowScope) in XlsxMarkupReader.Children(reader, cancellationToken, elementScope))
            {
                if (row != "row")
                {
                    reader.Skip();
                    continue;
                }

                var rawRowIndex = (uint)(previousRowIndex + 1);

                if (reader.GetAttribute("r") is { } rawRow
                    && !uint.TryParse(rawRow, NumberStyles.Integer, CultureInfo.InvariantCulture, out rawRowIndex))
                {
                    throw new InvalidDataException("Invalid row index.");
                }

                if (rawRowIndex is < 1 or > XlsxCellRange.MaxRows)
                {
                    throw new InvalidDataException("Row index out of range.");
                }

                var rowIndex = (int)rawRowIndex;

                if (rowIndex <= previousRowIndex)
                {
                    throw new InvalidDataException("Invalid row order.");
                }

                if (stopAtRangeEnd && rowIndex > range.EndRow)
                {
                    yield break;
                }

                previousRowIndex = rowIndex;
                var custom = reader.GetAttribute("customFormat");
                var hasCustomFormat = custom is not null && new BooleanValue { InnerText = custom }.Value;
                var rowStyleIndex = ReadStyleIndex(
                    hasCustomFormat ? reader.GetAttribute("s") : null,
                    out var rowStyleIssue
                );
                var previousColumnIndex = 0;
                foreach (var (cellElement, cellScope) in
                    XlsxMarkupReader.Children(reader, cancellationToken, rowScope))
                {
                    if (cellElement != "c")
                    {
                        reader.Skip();
                        continue;
                    }

                    int columnIndex;

                    if (reader.GetAttribute("r") is { } cellReference)
                    {
                        var (referenceRow, referenceColumn) = XlsxCellReferenceParser.Parse(cellReference);

                        if (referenceRow != rowIndex)
                        {
                            throw new InvalidDataException(
                                $"Cell '{cellReference}' is in row {referenceRow}, but its parent row is {rowIndex}."
                            );
                        }

                        columnIndex = referenceColumn;
                    }
                    else
                    {
                        columnIndex = previousColumnIndex + 1;
                    }

                    if (columnIndex > XlsxCellRange.MaxColumns)
                    {
                        throw new InvalidDataException("Column index out of range.");
                    }

                    if (columnIndex <= previousColumnIndex)
                    {
                        throw new InvalidDataException("Invalid column order.");
                    }

                    previousColumnIndex = columnIndex;

                    if (rowIndex >= range.StartRow
                        && rowIndex <= range.EndRow
                        && columnIndex >= range.StartColumn
                        && columnIndex <= range.EndColumn)
                    {
                        var columnStyle = columnStyles[columnIndex - range.StartColumn];

                        var implicitStyleIssue = rowStyleIssue == XlsxNumberFormatIssue.InvalidStyle
                            || columnStyle.Issue == XlsxNumberFormatIssue.InvalidStyle
                                ? XlsxNumberFormatIssue.InvalidStyle
                                : columnStyle.Issue;

                        yield return ReadCell(
                            reader, sheetName, rowIndex, columnIndex, rowStyleIndex, columnStyle.Index,
                            implicitStyleIssue, materialize, cancellationToken, cellScope
                        );
                    }
                    else
                    {
                        reader.Skip();
                    }
                }

                if (stopAtRangeEnd && rowIndex == range.EndRow)
                {
                    yield break;
                }
            }
        }

        // Check for trailing XML after the worksheet root.
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (!foundSheetData)
        {
            throw new InvalidDataException("The worksheet does not contain a sheetData element.");
        }
    }

    private WorksheetCell ReadCell(
        XmlReader reader,
        string sheetName,
        int row,
        int column,
        uint? rowStyleIndex,
        uint? columnStyleIndex,
        XlsxNumberFormatIssue implicitStyleIssue,
        bool materialize,
        CancellationToken cancellationToken,
        XlsxMarkupScope scope)
    {
        if (materialize)
        {
            return new WorksheetCell(
                row, column, new Cell(reader.ReadOuterXml()), "n", null, false, null, null,
                rowStyleIndex, columnStyleIndex, implicitStyleIssue
            );
        }

        var type = reader.GetAttribute("t") ?? "n";
        var style = reader.GetAttribute("s");
        string? value = null;
        string? inline = null;
        var hasFormula = false;

        foreach (var (element, elementScope) in XlsxMarkupReader.Children(reader, cancellationToken, scope))
        {
            switch (element)
            {
                case "v" when value is null:
                    value = XlsxCellValueReader.ReadValue(reader, Resources, sheetName, type == "str", cancellationToken);
                    break;
                case "is" when inline is null:
                    inline = XlsxCellValueReader.ReadRichText(reader, cancellationToken, elementScope, Resources, sheetName);
                    break;
                case "f":
                    hasFormula = true;
                    reader.Skip();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return new WorksheetCell(
            row, column, null, type, value, hasFormula, inline, style,
            rowStyleIndex, columnStyleIndex, implicitStyleIssue
        );
    }

    private static uint? ReadStyleIndex(
        string? value,
        out XlsxNumberFormatIssue issue)
    {
        issue = XlsxNumberFormatIssue.None;

        if (value is null)
        {
            return null;
        }

        if (uint.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var index))
        {
            return index;
        }

        issue = XlsxNumberFormatIssue.InvalidStyle;

        return null;
    }

    private static void ReadColumnStyle(
        XmlReader column,
        XlsxCellRange range,
        ColumnStyle[] styles)
    {
        uint min;
        uint max;

        try
        {
            min = uint.Parse(
                column.GetAttribute("min") ?? throw new InvalidDataException("Column definition has no minimum index."),
                CultureInfo.InvariantCulture
            );

            max = uint.Parse(
                column.GetAttribute("max") ?? throw new InvalidDataException("Column definition has no maximum index."),
                CultureInfo.InvariantCulture
            );
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new InvalidDataException("Invalid column definition.", ex);
        }

        if (min is < 1 or > XlsxCellRange.MaxColumns
            || max < min
            || max > XlsxCellRange.MaxColumns)
        {
            throw new InvalidDataException("Column definition is out of range.");
        }

        var start = Math.Max((int)min, range.StartColumn);
        var end = Math.Min((int)max, range.EndColumn);

        if (start > end)
        {
            return;
        }

        var styleIndex = ReadStyleIndex(column.GetAttribute("style"), out var issue);

        // A definition without a style is equivalent to the default style.
        var index = styleIndex ?? 0;
        var style = new ColumnStyle(true, index, issue);

        for (var columnIndex = start; columnIndex <= end; columnIndex++)
        {
            var position = columnIndex - range.StartColumn;
            var existing = styles[position];

            if (!existing.IsDefined)
            {
                styles[position] = style;

                continue;
            }

            if (existing.Issue == XlsxNumberFormatIssue.InvalidStyle
                || issue == XlsxNumberFormatIssue.InvalidStyle)
            {
                styles[position] = new ColumnStyle(
                    true,
                    null,
                    XlsxNumberFormatIssue.InvalidStyle
                );

                continue;
            }

            if (existing.Issue == XlsxNumberFormatIssue.AmbiguousStyle
                || existing.Index != index)
            {
                styles[position] = new ColumnStyle(
                    true,
                    null,
                    XlsxNumberFormatIssue.AmbiguousStyle
                );
            }
        }
    }

    private readonly record struct ColumnStyle(
        bool IsDefined,
        uint? Index,
        XlsxNumberFormatIssue Issue
    );
}
