using System.Globalization;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public static class XlsxIsoDateConverter
{
    private const int MaxIsoTextLength = 256;

    public static XlsxTemporalConversionResult Convert(string rawValue)
    {
        if (rawValue.Length > MaxIsoTextLength)
        {
            return Failure(
                rawValue,
                XlsxTemporalConversionIssue.UnsupportedIsoRepresentation
            );
        }

        var value = rawValue.Trim();

        DateOnly? date = null;
        var clockText = value.AsSpan();

        if (value.Length >= 10 && value[4] == '-' && value[7] == '-')
        {
            if (!DateOnly.TryParseExact(
                value.AsSpan(0, 10),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsedDate))
            {
                return Failure(
                    rawValue,
                    XlsxTemporalConversionIssue.InvalidIsoValue
                );
            }

            if (value.Length == 10)
            {
                return new XlsxTemporalConversionResult(
                    XlsxNumberFormatKind.Date,
                    rawValue,
                    value,
                    XlsxTemporalConversionIssue.None
                );
            }

            if (value[10] is not ('T' or 't' or ' '))
            {
                return Failure(
                    rawValue,
                    XlsxTemporalConversionIssue.UnsupportedIsoRepresentation
                );
            }

            date = parsedDate;
            clockText = clockText[11..];
        }

        if (!TemporalText.TrySplitClock(clockText, out var clock, out var fraction, out var offsetText))
        {
            return Failure(
                rawValue,
                XlsxTemporalConversionIssue.UnsupportedIsoRepresentation
            );
        }

        if (!TimeOnly.TryParseExact(
            clock,
            clock.Length == 5 ? "HH:mm" : "HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var time))
        {
            return Failure(
                rawValue,
                XlsxTemporalConversionIssue.InvalidIsoValue
            );
        }

        TimeSpan? offset = null;

        var issue = XlsxTemporalConversionIssue.None;

        if (offsetText.Length > 0)
        {
            if (date is null || !TemporalText.TryParseOffset(offsetText, out var parsedOffset))
            {
                return Failure(
                    rawValue,
                    XlsxTemporalConversionIssue.UnsupportedUtcOffset
                );
            }

            offset = parsedOffset;

            if (parsedOffset != TimeSpan.Zero)
            {
                issue |= XlsxTemporalConversionIssue.OffsetNormalizationRequired;
            }
        }

        var microseconds = RoundFraction(fraction, out var precisionLoss);

        if (precisionLoss)
        {
            issue |= XlsxTemporalConversionIssue.PrecisionLoss;
        }

        var ticks = time.Ticks + microseconds * TimeSpan.TicksPerMicrosecond;

        var kind = date is null
            ? XlsxNumberFormatKind.Time
            : XlsxNumberFormatKind.DateTime;

        if (ticks >= TimeSpan.TicksPerDay)
        {
            return new XlsxTemporalConversionResult(
                kind,
                rawValue,
                null,
                issue | XlsxTemporalConversionIssue.PrecisionLoss,
                offset is null ? null : offsetText.ToString()
            );
        }

        time = new TimeOnly(ticks);

        if (date is null)
        {
            return new XlsxTemporalConversionResult(
                kind,
                rawValue,
                time.ToString(
                    "HH:mm:ss.ffffff",
                    CultureInfo.InvariantCulture),
                issue
            );
        }

        var dateTime = date.Value.ToDateTime(time);

        if (offset is { } utcOffset)
        {
            var utcTicks = dateTime.Ticks - utcOffset.Ticks;

            if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            {
                return new XlsxTemporalConversionResult(
                    kind,
                    rawValue,
                    null,
                    issue | XlsxTemporalConversionIssue.InvalidCalendarDate,
                    offsetText.ToString()
                );
            }

            var utcDateTime = new DateTime(
                utcTicks,
                DateTimeKind.Utc
            );

            return new XlsxTemporalConversionResult(
                kind,
                rawValue,
                utcDateTime.ToString(
                    "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",
                    CultureInfo.InvariantCulture),
                issue,
                offsetText.ToString()
            );
        }

        return new XlsxTemporalConversionResult(
            kind,
            rawValue,
            dateTime.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.ffffff",
                CultureInfo.InvariantCulture),
            issue
        );
    }

    private static long RoundFraction(
        ReadOnlySpan<char> digits,
        out bool precisionLoss)
    {
        long microseconds = 0;

        for (var index = 0; index < 6; index++)
        {
            microseconds *= 10;

            if (index < digits.Length)
            {
                microseconds += digits[index] - '0';
            }
        }

        precisionLoss = digits.Length > 6 && digits[6..].IndexOfAnyExcept('0') >= 0;

        if (precisionLoss && (digits[6] > '5' || (digits[6] == '5' && (digits[7..].IndexOfAnyExcept('0') >= 0
            || microseconds % 2 != 0))))
        {
            microseconds++;
        }

        return microseconds;
    }

    private static XlsxTemporalConversionResult Failure(
        string rawValue,
        XlsxTemporalConversionIssue issue)
    {
        return new XlsxTemporalConversionResult(
            XlsxNumberFormatKind.Unknown,
            rawValue,
            null,
            issue
        );
    }
}
