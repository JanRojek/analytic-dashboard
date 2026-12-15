using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record DelimitedTextImportConfiguration : IImportConfiguration
{
    public char Delimiter { get; }

    public CsvFileEncoding Encoding { get; }

    public bool HasHeader { get; }

    public char? Quote { get; }

    public char? Escape { get; }

    public bool ImportAllColumnsAsText { get; }

    public int SkipLeadingLines { get; }

    public const int MaxSkipLeadingLines = 10_000;

    public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
    {
        return sourceFormat == ImportSourceFormat.Csv;
    }

    public DelimitedTextImportConfiguration(
        char delimiter,
        CsvFileEncoding encoding,
        bool hasHeader,
        char? quote,
        char? escape,
        bool importAllColumnsAsText,
        int skipLeadingLines = 0)
    {
        if (delimiter is not (',' or ';' or '\t' or '|'))
        {
            throw new ArgumentOutOfRangeException(nameof(delimiter));
        }

        if (!Enum.IsDefined(encoding))
        {
            throw new ArgumentOutOfRangeException(nameof(encoding));
        }

        if (quote is not (null or '"' or '\''))
        {
            throw new ArgumentOutOfRangeException(nameof(quote));
        }

        if (escape is not (null or '"' or '\'' or '\\'))
        {
            throw new ArgumentOutOfRangeException(nameof(escape));
        }

        if (quote is null && escape is not null)
        {
            throw new ArgumentException(
                "Escape must be disabled when quoting is disabled.",
                nameof(escape)
            );
        }

        if (skipLeadingLines is < 0 or > MaxSkipLeadingLines)
        {
            throw new ArgumentOutOfRangeException(nameof(skipLeadingLines));
        }

        Delimiter = delimiter;
        Encoding = encoding;
        HasHeader = hasHeader;
        Quote = quote;
        Escape = escape;
        ImportAllColumnsAsText = importAllColumnsAsText;
        SkipLeadingLines = skipLeadingLines;
    }
}
