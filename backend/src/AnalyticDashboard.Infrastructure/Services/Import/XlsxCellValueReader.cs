using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public static class XlsxCellValueReader
{
    public static XlsxCellValue Read(
        Cell cell,
        IReadOnlyList<string> sharedStrings)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(sharedStrings);

        var type = cell.DataType?.InnerText ?? "n";
        var hasFormula = cell.CellFormula is not null;
        var inlineString = cell.InlineString;
        var cellValue = cell.CellValue;

        return Read(
            type,
            hasFormula,
            inlineString is null ? null : ReadRichText(inlineString),
            type == "str" && cellValue is not null ? DecodeEscapedText(cellValue.Text) : cellValue?.Text,
            sharedStrings
        );
    }

    internal static XlsxCellValue Read(
        string type,
        bool hasFormula,
        string? inlineString,
        string? value,
        IReadOnlyList<string> sharedStrings)
    {
        if (!IsSupportedType(type))
        {
            throw new InvalidDataException("Unsupported XLSX cell type.");
        }

        if (IsBlank(type, hasFormula, inlineString, value))
        {
            return new XlsxCellValue(XlsxCellValueKind.Blank, null);
        }

        if (type == "inlineStr")
        {
            if (value is not null || hasFormula)
            {
                throw new InvalidDataException("Invalid inline string cell.");
            }

            return new XlsxCellValue(XlsxCellValueKind.Text, inlineString!);
        }

        if (inlineString is not null)
        {
            throw new InvalidDataException("Unexpected inline string.");
        }

        if (value is null)
        {
            return new XlsxCellValue(XlsxCellValueKind.MissingFormulaResult, null);
        }

        if (value.Length == 0 && type != "str")
        {
            if (hasFormula)
            {
                return new XlsxCellValue(XlsxCellValueKind.MissingFormulaResult, null);
            }

            throw new InvalidDataException("Missing XLSX cell value.");
        }

        return type switch
        {
            "n" => ReadNumber(value),

            "s" => ReadSharedString(value, sharedStrings),

            "str" => new XlsxCellValue(XlsxCellValueKind.Text, value),

            "b" => ReadBoolean(value),

            "e" => new XlsxCellValue(XlsxCellValueKind.Error, value),

            "d" => new XlsxCellValue(XlsxCellValueKind.IsoDate, value),

            _ => throw new InvalidDataException("Unsupported XLSX cell type.")
        };
    }

    internal static bool IsBlank(string type, bool hasFormula, string? inlineString, string? value) =>
        IsSupportedType(type) && !hasFormula && inlineString is null
        && (value is null || type == "n" && value.Length == 0);

    private static bool IsSupportedType(string type)
    {
        return type is "n" or "s" or "str" or "inlineStr" or "b" or "e" or "d";
    }

    private static XlsxCellValue ReadNumber(string value)
    {
        if (!double.TryParse(
                value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var number)
            || !double.IsFinite(number))
        {
            throw new InvalidDataException("Invalid XLSX numeric value.");
        }

        return new XlsxCellValue(XlsxCellValueKind.Number, value);
    }

    private static XlsxCellValue ReadBoolean(string value)
    {
        var normalizedValue = value switch
        {
            "1" or "true" => "true",
            "0" or "false" => "false",

            _ => throw new InvalidDataException("Invalid XLSX boolean value.")
        };

        return new XlsxCellValue(XlsxCellValueKind.Boolean, normalizedValue);
    }

    private static XlsxCellValue ReadSharedString(
        string value,
        IReadOnlyList<string> sharedStrings)
    {
        if (!int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var index)
            || index < 0
            || index >= sharedStrings.Count)
        {
            throw new InvalidDataException("Invalid shared string index.");
        }

        return new XlsxCellValue(XlsxCellValueKind.Text, sharedStrings[index]);
    }

    internal static string ReadRichText(
        XmlReader reader,
        CancellationToken cancellationToken,
        XlsxMarkupScope scope,
        XlsxResourceOptions resources,
        string? sheet)
    {
        string? first = null;
        StringBuilder? builder = null;
        foreach (var (element, elementScope) in XlsxMarkupReader.Children(reader, cancellationToken, scope))
        {
            string? text = null;
            if (element == "t")
            {
                text = ReadValue(reader, resources, sheet, escaped: true, cancellationToken);
            }
            else if (element == "r")
            {
                foreach (var (child, _) in XlsxMarkupReader.Children(reader, cancellationToken, elementScope))
                {
                    if (child == "t" && text is null)
                    {
                        text = ReadValue(reader, resources, sheet, escaped: true, cancellationToken);
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
            }
            else
            {
                reader.Skip();
            }

            if (text is null)
            {
                continue;
            }

            var value = text;
            resources.CheckCellText((long)(builder?.Length ?? first?.Length ?? 0) + value.Length, sheet);
            if (first is null)
            {
                first = value;
            }
            else
            {
                builder ??= new StringBuilder(first);
                builder.Append(value);
            }
        }

        return builder?.ToString() ?? first ?? string.Empty;
    }

    internal static string ReadValue(
        XmlReader reader,
        XlsxResourceOptions resources,
        string? sheet,
        bool escaped,
        CancellationToken cancellationToken)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return string.Empty;
        }

        // A single OOXML escape occupies seven characters before decoding.
        // Keep the raw buffer bounded without rejecting escaped text at the limit.
        var maxRaw = resources.MaxCellTextUnits * (escaped ? 7 : 1);
        var buffer = ArrayPool<char>.Shared.Rent(1024);
        try
        {
            reader.ReadStartElement();
            StringBuilder? result = null;
            while (reader.NodeType != XmlNodeType.EndElement)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction)
                {
                    reader.Read();
                    continue;
                }

                if (reader.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA
                    or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace))
                {
                    throw new InvalidDataException("Invalid XLSX cell text.");
                }

                int read;
                while ((read = reader.ReadValueChunk(buffer, 0, buffer.Length)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var length = (result?.Length ?? 0) + read;
                    if (length > maxRaw)
                    {
                        resources.CheckCellText(escaped ? (length + 6) / 7 : length, sheet);
                    }

                    result ??= new StringBuilder(read);
                    result.Append(buffer, 0, read);
                }

                reader.Read();
            }

            reader.ReadEndElement();
            var value = result?.ToString() ?? string.Empty;
            if (escaped)
            {
                value = DecodeEscapedText(value);
                resources.CheckCellText(value.Length, sheet);
            }

            return value;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    private static string ReadRichText(OpenXmlElement element)
    {
        var builder = new StringBuilder();

        foreach (var child in element.ChildElements)
        {
            if (child is Text text)
            {
                builder.Append(DecodeEscapedText(text.Text));
            }
            else if (child is Run run && run.GetFirstChild<Text>() is { } runText)
            {
                builder.Append(DecodeEscapedText(runText.Text));
            }
        }

        return builder.ToString();
    }

    private static string DecodeEscapedText(string value)
    {
        if (!value.Contains("_x", StringComparison.Ordinal))
        {
            return value;
        }

        return Regex.Replace(
            value,
            "_x([0-9A-Fa-f]{4})_",
            static match => ((char)ushort.Parse(
                match.Groups[1].Value,
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture)).ToString());
    }

    public static IReadOnlyList<string> ReadSharedStrings(
        SharedStringTablePart? part,
        CancellationToken cancellationToken) =>
        ReadSharedStrings(part, new XlsxResourceOptions(), null, cancellationToken);

    internal static IReadOnlyList<string> ReadSharedStrings(
        SharedStringTablePart? part,
        XlsxResourceOptions resources,
        string? sheet,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (part is null)
        {
            return Array.Empty<string>();
        }

        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = XlsxPackageGuard.MaxCharactersInPart
        });
        reader.MoveToContent();
        var ns = reader.NamespaceURI;
        if (reader.LocalName != "sst"
            || ns is not ("http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                or "http://purl.oclc.org/ooxml/spreadsheetml/main"))
        {
            throw new InvalidDataException("Invalid shared string table.");
        }

        var scope = XlsxMarkupScope.ForWorksheet(part.Uri.OriginalString).Enter(reader, ns);
        List<string> strings = [];
        long units = 0;
        foreach (var (element, itemScope) in XlsxMarkupReader.Children(reader, cancellationToken, scope))
        {
            if (element != "si")
            {
                reader.Skip();
                continue;
            }

            if (strings.Count >= resources.MaxSharedStrings)
            {
                throw new ImportResourceLimitException("XLSX shared strings", "entries",
                    resources.MaxSharedStrings, strings.Count + 1L, sheet);
            }

            var text = ReadRichText(reader, cancellationToken, itemScope, resources, sheet);
            units += text.Length;
            if (units > resources.MaxSharedStringUnits)
            {
                throw new ImportResourceLimitException("XLSX shared strings", "UTF-16 units",
                    resources.MaxSharedStringUnits, units, sheet);
            }

            strings.Add(text);
        }

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return strings.AsReadOnly();
    }
}
