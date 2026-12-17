using System.Globalization;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class CsvDialectEvidence
{
    private static readonly NumberFormatInfo DecimalComma = new() { NumberDecimalSeparator = "," };

    private readonly HashSet<char> _recordDelimiters = [];
    private char[] _record = new char[128];

    private bool _hasFirstRecord;
    private bool _textualHeader;
    private bool _startsWithDate;
    private bool _startsWithTime;

    public void Observe(char character, long offset, bool outsideQuotes)
    {
        if (offset < DuckDbCsvRecordLimit.Bytes)
        {
            if (offset == _record.Length)
            {
                Array.Resize(ref _record, Math.Min(_record.Length * 2, DuckDbCsvRecordLimit.Bytes));
            }

            _record[(int)offset] = character;
        }

        if (outsideQuotes && character != ' ' && IsCandidateDelimiter(character))
        {
            _recordDelimiters.Add(character);
        }
    }

    public bool CompleteRecord(long length)
    {
        if (length == 0)
        {
            return false;
        }

        var value = _record.AsSpan(0, length <= _record.Length ? (int)length : 0);
        if (!_hasFirstRecord)
        {
            _hasFirstRecord = true;
            _textualHeader = ContainsLetter(value);
            _startsWithDate = IsScalarValue(value, '-');
            _startsWithTime = IsScalarValue(value, ':');
            var splitHeader = _recordDelimiters.Count > 0;
            _recordDelimiters.Clear();
            return splitHeader;
        }

        var conflicting = false;
        foreach (var delimiter in _recordDelimiters)
        {
            var scalar = _textualHeader && IsScalarValue(value, delimiter) && (delimiter switch
            {
                '-' or '/' => !_startsWithDate,
                ':' => !_startsWithTime,
                _ => true
            });
            if (!scalar)
            {
                conflicting = true;
                break;
            }
        }

        _recordDelimiters.Clear();
        return conflicting;
    }

    public static bool IsCandidateDelimiter(char character) =>
        character is not ('"' or '\'' or '\\')
        && (char.IsPunctuation(character) || char.IsSymbol(character) || character is ' ' or '\t');

    public static bool IsScalarValue(ReadOnlySpan<char> value, char? delimiter) => delimiter switch
    {
        '+' or '-' when !value.IsEmpty && value[0] == delimiter
            && IsDecimal(value, useDecimalComma: value.Contains(',')) => true,
        ':' => TimeOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        '-' or '/' => DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        '.' or ',' => IsDecimal(value, useDecimalComma: delimiter == ','),
        _ => false
    };

    private static bool IsDecimal(ReadOnlySpan<char> value, bool useDecimalComma) =>
        decimal.TryParse(
            value,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            useDecimalComma ? DecimalComma : CultureInfo.InvariantCulture.NumberFormat,
            out _);

    public static bool ContainsLetter(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (char.IsLetter(character))
            {
                return true;
            }
        }

        return false;
    }
}
