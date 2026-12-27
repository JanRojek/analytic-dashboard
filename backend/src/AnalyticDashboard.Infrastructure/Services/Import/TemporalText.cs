using System.Globalization;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class TemporalText
{
    internal static bool TrySplitClock(
        ReadOnlySpan<char> value,
        out ReadOnlySpan<char> clock,
        out ReadOnlySpan<char> fraction,
        out ReadOnlySpan<char> offset)
    {
        clock = fraction = offset = default;
        if (value.Length < 5 || value[2] != ':' || !IsDigitPair(value) || !IsDigitPair(value[3..]))
        {
            return false;
        }

        var hasSeconds = value.Length > 5 && value[5] == ':';
        if (hasSeconds && (value.Length < 8 || !IsDigitPair(value[6..])))
        {
            return false;
        }

        var length = hasSeconds ? 8 : 5;
        clock = value[..length];
        var rest = value[length..];
        if (!rest.IsEmpty && rest[0] is '.' or ',')
        {
            if (!hasSeconds)
            {
                return false;
            }

            rest = rest[1..];
            var count = 0;
            while (count < rest.Length && char.IsAsciiDigit(rest[count]))
            {
                count++;
            }

            if (count == 0)
            {
                return false;
            }

            fraction = rest[..count];
            rest = rest[count..];
        }

        offset = rest;
        return offset.IsEmpty
            || offset is "Z" or "z"
            || offset.Length == 6 && offset[0] is '+' or '-' && offset[3] == ':'
                && IsDigitPair(offset[1..]) && IsDigitPair(offset[4..]);
    }

    private static bool IsDigitPair(ReadOnlySpan<char> value) =>
        char.IsAsciiDigit(value[0]) && char.IsAsciiDigit(value[1]);

    internal static bool TryParseOffset(
        ReadOnlySpan<char> value,
        out TimeSpan offset)
    {
        offset = TimeSpan.Zero;

        if (value is "Z" or "z")
        {
            return true;
        }

        var hours = (value[1] - '0') * 10 + value[2] - '0';
        var minutes = (value[4] - '0') * 10 + value[5] - '0';

        if (hours > 14
            || minutes >= 60
            || (hours == 14 && minutes != 0)
            || value is "-00:00")
        {
            return false;
        }

        var sign = value[0] == '-' ? -1 : 1;
        offset = TimeSpan.FromMinutes(sign * (hours * 60 + minutes));
        return true;
    }

    // Called only for validated values. UTC text already in the output format
    // can go straight to DuckDB, without a second parse in the scalar function.
    public static bool IsCanonicalUtc(ReadOnlySpan<char> source, string type) =>
        type is "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE"
        && source.Length == 27 && source[4] == '-' && source[10] == 'T'
        && source[19] == '.' && source[26] == 'Z';

    public static TemporalIssue? Validate(string source, ImportColumnDefinition column) =>
        Parse(source, column, out _, out _);

    public static TemporalIssue? Convert(string source, ImportColumnDefinition column, out string? normalized)
    {
        normalized = null;
        var issue = Parse(source, column, out var timestamp, out var nanoseconds);
        if (issue is not null)
        {
            return issue;
        }

        if (column.Type == "TIMESTAMP_NS")
        {
            normalized = nanoseconds.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        var format = column.Type switch
        {
            "DATE" => "yyyy-MM-dd",
            "TIME" => "HH:mm:ss.ffffff",
            "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE" => "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",
            _ => "yyyy-MM-dd'T'HH:mm:ss.ffffff"
        };
        Span<char> buffer = stackalloc char[27];
        timestamp.TryFormat(buffer, out var written, format, CultureInfo.InvariantCulture);
        var text = buffer[..written];
        normalized = text.SequenceEqual(source) ? source : new string(text);
        return null;
    }

    private static TemporalIssue? Parse(
        ReadOnlySpan<char> source,
        ImportColumnDefinition column,
        out DateTime timestamp,
        out long nanoseconds)
    {
        timestamp = default;
        nanoseconds = 0;
        if (source.Length > 256)
        {
            return TemporalIssue.InvalidTemporalValue;
        }

        var value = source.Trim();
        var target = column.Type;
        var zoned = target is "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE";
        var dateLength = value.IndexOfAny('T', 't', ' ');
        if (dateLength < 0)
        {
            dateLength = value.Length;
        }

        var dateText = value[..dateLength];
        var separator = dateText.IndexOfAny('.', '/');
        var hasDate = dateLength == 10 && value[4] == '-'
            || dateLength is >= 8 and <= 10 && separator is 1 or 2;
        DateOnly date = default;
        if (hasDate)
        {
            if (target == "TIME")
            {
                return TemporalIssue.DateComponentNotAllowed;
            }

            var format = column.DateFormat;
            if (format is null && separator >= 0 && value[separator] == '/')
            {
                return TemporalIssue.AmbiguousDate;
            }

            format ??= separator < 0 ? "yyyy-MM-dd" : "dd.MM.yyyy";
            format = format switch
            {
                "dd.MM.yyyy" => "d.M.yyyy",
                "dd/MM/yyyy" => "d/M/yyyy",
                "MM/dd/yyyy" => "M/d/yyyy",
                _ => format
            };
            if (!DateOnly.TryParseExact(dateText, format, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out date))
            {
                return TemporalIssue.InvalidDate;
            }

            if (target == "DATE")
            {
                timestamp = date.ToDateTime(TimeOnly.MinValue);
                return value.Length == dateLength ? null : TemporalIssue.TimeComponentNotAllowed;
            }
        }
        else if (target != "TIME")
        {
            return TemporalIssue.InvalidDate;
        }

        var clockText = !hasDate ? value : value.Length == dateLength ? "00:00:00" : value[(dateLength + 1)..];
        if (!TrySplitClock(clockText, out var clock, out var fraction, out var offsetText)
            || !TimeOnly.TryParseExact(clock, clock.Length == 5 ? "HH:mm" : "HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return TemporalIssue.InvalidTime;
        }

        if (zoned && offsetText.IsEmpty)
        {
            return TemporalIssue.MissingUtcOffset;
        }

        if (!zoned && !offsetText.IsEmpty)
        {
            return TemporalIssue.UnexpectedUtcOffset;
        }

        var precision = target switch
        {
            "TIMESTAMP_S" => 0,
            "TIMESTAMP_MS" => 3,
            "TIMESTAMP_NS" => 9,
            _ => 6
        };
        if (fraction.Length > precision && fraction[precision..].IndexOfAnyExcept('0') >= 0)
        {
            return TemporalIssue.TemporalPrecisionLoss;
        }

        var digits = 0;
        var width = target == "TIMESTAMP_NS" ? 9 : 6;
        for (var i = 0; i < width; i++)
        {
            digits *= 10;
            if (i < fraction.Length)
            {
                digits += fraction[i] - '0';
            }
        }

        timestamp = date.ToDateTime(time);
        if (zoned)
        {
            if (!TryParseOffset(offsetText, out var offset))
            {
                return TemporalIssue.InvalidUtcOffset;
            }

            var ticks = timestamp.Ticks - offset.Ticks;
            if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
            {
                return TemporalIssue.TemporalOutOfRange;
            }

            timestamp = new DateTime(ticks);
        }

        if (target == "TIMESTAMP_NS")
        {
            var ns = (Int128)(timestamp.Ticks - DateTime.UnixEpoch.Ticks) * 100 + digits;
            // DuckDB reserves its extreme Int64 values for infinities.
            if (ns <= long.MinValue + 1 || ns >= long.MaxValue)
            {
                return TemporalIssue.TemporalOutOfRange;
            }

            nanoseconds = (long)ns;
        }
        else
        {
            timestamp = timestamp.AddTicks(digits * TimeSpan.TicksPerMicrosecond);
        }

        return null;
    }

    public static string Projection(string source, string type) => type switch
    {
        "TIMESTAMP_NS" => $"make_timestamp_ns(CAST({source} AS BIGINT))",
        "TIMESTAMP_S" or "TIMESTAMP_MS" => $"CAST({source} AS TIMESTAMP)",
        _ => $"CAST({source} AS {type})"
    };
}