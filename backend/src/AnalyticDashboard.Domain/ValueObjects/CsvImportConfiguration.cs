namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvImportConfiguration
{
    public char Delimiter { get; }

    public CsvFileEncoding Encoding { get; }

    public bool HasHeader { get; }

    public char? Quote { get; }

    public char? Escape { get; }

    public bool ImportAllColumnsAsText { get; }

    public CsvImportConfiguration(
        char delimiter,
        CsvFileEncoding encoding,
        bool hasHeader,
        char? quote,
        char? escape,
        bool importAllColumnsAsText)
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

        Delimiter = delimiter;
        Encoding = encoding;
        HasHeader = hasHeader;
        Quote = quote;
        Escape = escape;
        ImportAllColumnsAsText = importAllColumnsAsText;
    }
}
