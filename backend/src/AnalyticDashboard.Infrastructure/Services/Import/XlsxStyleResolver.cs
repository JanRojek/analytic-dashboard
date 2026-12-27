using DocumentFormat.OpenXml.Spreadsheet;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxStyleResolver
{
    private readonly ResolvedFormat[] _styles;

    public XlsxStyleResolver(Stylesheet? stylesheet)
    {
        var customFormats = ReadCustomFormats(stylesheet);

        var parentStyles = stylesheet?.CellStyleFormats?
            .Elements<CellFormat>()
            .ToArray() ?? [];

        _styles = stylesheet?.CellFormats?
            .Elements<CellFormat>()
            .Select(style => ResolveStyle(
                style,
                parentStyles,
                customFormats))
            .ToArray() ?? [];
    }

    public XlsxNumberFormatClassification Classify(
        uint? cellStyleIndex,
        string rawValue,
        uint? rowStyleIndex = null,
        uint? columnStyleIndex = null)
    {
        if (cellStyleIndex is { } explicitIndex)
        {
            return ClassifyStyle(explicitIndex, rawValue);
        }

        var result = ClassifyStyle(0, rawValue);

        if (result.Issue != XlsxNumberFormatIssue.None)
        {
            return result;
        }

        if (rowStyleIndex is { } rowIndex)
        {
            var rowResult = ClassifyStyle(rowIndex, rawValue);

            if (rowResult.Issue != XlsxNumberFormatIssue.None)
            {
                return rowResult;
            }

            if (rowResult.Kind != result.Kind)
            {
                return Failure(XlsxNumberFormatIssue.AmbiguousStyle);
            }
        }

        if (columnStyleIndex is { } columnIndex)
        {
            var columnResult = ClassifyStyle(columnIndex, rawValue);

            if (columnResult.Issue != XlsxNumberFormatIssue.None)
            {
                return columnResult;
            }

            if (columnResult.Kind != result.Kind)
            {
                return Failure(XlsxNumberFormatIssue.AmbiguousStyle);
            }
        }

        return result;
    }

    private XlsxNumberFormatClassification ClassifyStyle(
        uint styleIndex,
        string rawValue)
    {
        if (_styles.Length == 0 && styleIndex == 0)
        {
            return new XlsxNumberFormatClassification(XlsxNumberFormatKind.Number);
        }

        if (styleIndex >= _styles.Length)
        {
            return Failure(XlsxNumberFormatIssue.InvalidStyle);
        }

        return _styles[(int)styleIndex].Classify(rawValue);
    }

    private static Dictionary<uint, ResolvedFormat> ReadCustomFormats(Stylesheet? stylesheet)
    {
        Dictionary<uint, ResolvedFormat> formats = [];

        var definitions = stylesheet?.NumberingFormats?
            .Elements<NumberingFormat>() ?? [];

        foreach (var definition in definitions)
        {
            if (definition.NumberFormatId?.Value is not { } id)
            {
                throw new InvalidDataException("Number format definition has no id.");
            }

            if (formats.ContainsKey(id))
            {
                formats[id] = new ResolvedFormat(Failure(XlsxNumberFormatIssue.DuplicateNumberFormat));

                continue;
            }

            var formatCode = definition.FormatCode?.Value;

            formats.Add(
                id,
                formatCode is null
                    ? new ResolvedFormat(
                        Failure(XlsxNumberFormatIssue.InvalidFormat))
                    : new ResolvedFormat(
                        new XlsxNumberFormatClassification(
                            XlsxNumberFormatKind.Unknown),
                        XlsxCustomNumberFormat.Parse(formatCode)));
        }

        return formats;
    }

    private static ResolvedFormat ResolveStyle(
        CellFormat style,
        CellFormat[] parentStyles,
        IReadOnlyDictionary<uint, ResolvedFormat> customFormats)
    {
        try
        {
            var formatId = style.NumberFormatId?.Value ?? 0;

            if (style.FormatId?.Value is { } parentIndex)
            {
                if (parentIndex >= parentStyles.Length)
                {
                    return new ResolvedFormat(Failure(XlsxNumberFormatIssue.InvalidStyle));
                }

                var parentFormatId = parentStyles[(int)parentIndex].NumberFormatId?.Value ?? 0;

                if (style.ApplyNumberFormat?.Value == false && formatId != parentFormatId)
                {
                    return new ResolvedFormat(Failure(XlsxNumberFormatIssue.AmbiguousStyle));
                }
            }

            if (customFormats.TryGetValue(formatId, out var customFormat))
            {
                return customFormat;
            }

            if (formatId >= 164)
            {
                return new ResolvedFormat(Failure(XlsxNumberFormatIssue.MissingNumberFormat));
            }

            var kind = XlsxNumberFormatClassifier.ClassifyBuiltIn(formatId);

            return new ResolvedFormat(
                kind == XlsxNumberFormatKind.Unknown
                    ? Failure(XlsxNumberFormatIssue.UnsupportedFormat)
                    : new XlsxNumberFormatClassification(kind));
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            return new ResolvedFormat(Failure(XlsxNumberFormatIssue.InvalidStyle));
        }
    }

    private static XlsxNumberFormatClassification Failure(XlsxNumberFormatIssue issue)
    {
        return new XlsxNumberFormatClassification(XlsxNumberFormatKind.Unknown, issue);
    }

    private readonly record struct ResolvedFormat(
        XlsxNumberFormatClassification Classification,
        XlsxCustomNumberFormat? CustomFormat = null)
    {
        public XlsxNumberFormatClassification Classify(string rawValue)
        {
            return CustomFormat?.Classify(rawValue) ?? Classification;
        }
    }
}
