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
            cellValue?.Text,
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

            "str" => new XlsxCellValue(XlsxCellValueKind.Text, DecodeEscapedText(value)),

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
        XlsxMarkupScope scope)
    {
        string? first = null;
        StringBuilder? builder = null;
        foreach (var (element, elementScope) in XlsxMarkupReader.Children(reader, cancellationToken, scope))
        {
            string? text = null;
            if (element == "t")
            {
                text = reader.ReadElementContentAsString();
            }
            else if (element == "r")
            {
                foreach (var (child, _) in XlsxMarkupReader.Children(reader, cancellationToken, elementScope))
                {
                    if (child == "t" && text is null)
                    {
                        text = reader.ReadElementContentAsString();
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

            var value = DecodeEscapedText(text);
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
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (part is null)
        {
            return Array.Empty<string>();
        }

        using var reader = OpenXmlReader.Create(part);

        List<string> strings = [];
        var foundTable = false;

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!reader.IsStartElement)
            {
                continue;
            }

            if (reader.Depth == 0)
            {
                if (reader.ElementType != typeof(SharedStringTable))
                {
                    throw new InvalidDataException("Invalid shared string table.");
                }

                foundTable = true;
                continue;
            }

            if (reader.Depth != 1 || reader.ElementType != typeof(SharedStringItem))
            {
                continue;
            }

            if (reader.LoadCurrentElement() is not SharedStringItem item)
            {
                throw new InvalidDataException("Failed to read shared string item.");
            }

            strings.Add(ReadRichText(item));
        }

        if (!foundTable)
        {
            throw new InvalidDataException("Missing shared string table.");
        }

        return strings.AsReadOnly();
    }
}
