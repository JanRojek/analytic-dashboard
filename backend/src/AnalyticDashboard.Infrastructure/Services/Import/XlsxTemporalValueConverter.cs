using System.Globalization;
using System.Numerics;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public static class XlsxTemporalValueConverter
{
    private const long MicrosecondsPerDay = 86_400_000_000;
    private const int MaxSerialTextLength = 256;
    private const int MaxAbsoluteDecimalOrder = 512;

    private static readonly DateOnly Epoch1900 = new(1899, 12, 31);
    private static readonly DateOnly Epoch1904 = new(1904, 1, 1);

    public static XlsxTemporalConversionResult Convert(
        string rawValue,
        XlsxNumberFormatKind kind,
        bool uses1904DateSystem)
    {
        if (kind is not (
            XlsxNumberFormatKind.Date
            or XlsxNumberFormatKind.DateTime
            or XlsxNumberFormatKind.Time
            or XlsxNumberFormatKind.Duration))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var parseIssue = ParseSerial(
            rawValue,
            out var numerator,
            out var denominator
        );

        if (parseIssue != XlsxTemporalConversionIssue.None)
        {
            return Failure(kind, rawValue, parseIssue);
        }

        var days = BigInteger.DivRem(
            numerator,
            denominator,
            out var fractionalDay
        );

        var epoch = uses1904DateSystem ? Epoch1904 : Epoch1900;

        if (kind is XlsxNumberFormatKind.Date or XlsxNumberFormatKind.DateTime)
        {
            var maxSerial =
                DateOnly.MaxValue.DayNumber
                - epoch.DayNumber
                + (uses1904DateSystem ? 0 : 1);

            if (numerator.Sign < 0
                || days < (uses1904DateSystem ? 0 : 1)
                || days > maxSerial)
            {
                return Failure(
                    kind,
                    rawValue,
                    XlsxTemporalConversionIssue.InvalidCalendarDate
                );
            }

            if (!uses1904DateSystem && days == 60)
            {
                return Failure(
                    kind,
                    rawValue,
                    XlsxTemporalConversionIssue.NonexistentExcelDate
                );
            }
        }

        if (kind == XlsxNumberFormatKind.Time && (numerator.Sign < 0 || numerator >= denominator))
        {
            return Failure(
                kind,
                rawValue,
                XlsxTemporalConversionIssue.TimeOutsideDay
            );
        }

        var scaledNumerator = numerator * MicrosecondsPerDay;

        if (kind == XlsxNumberFormatKind.Duration
            && (scaledNumerator < long.MinValue * denominator
                || scaledNumerator > long.MaxValue * denominator))
        {
            return Failure(
                kind,
                rawValue,
                XlsxTemporalConversionIssue.DurationOutOfRange
            );
        }

        var roundedMicroseconds = RoundMicroseconds(
            scaledNumerator,
            denominator,
            out var exact
        );

        var issue = exact
            || PreservesExcelNumber(rawValue, roundedMicroseconds)
                ? XlsxTemporalConversionIssue.None
                : XlsxTemporalConversionIssue.PrecisionLoss;

        if (kind == XlsxNumberFormatKind.Duration)
        {
            return new XlsxTemporalConversionResult(
                kind,
                rawValue,
                roundedMicroseconds.ToString(
                    CultureInfo.InvariantCulture),
                issue
            );
        }

        var microsecondsOfDay = roundedMicroseconds - days * MicrosecondsPerDay;

        if (microsecondsOfDay.Sign < 0 || microsecondsOfDay >= MicrosecondsPerDay)
        {
            return Failure(
                kind,
                rawValue,
                XlsxTemporalConversionIssue.PrecisionLoss
            );
        }

        var time = new TimeOnly((long)microsecondsOfDay * TimeSpan.TicksPerMicrosecond);

        if (kind == XlsxNumberFormatKind.Time)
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

        var calendarDays = (int)days;

        if (!uses1904DateSystem && calendarDays > 60)
        {
            calendarDays--;
        }

        var date = epoch.AddDays(calendarDays);

        if (kind == XlsxNumberFormatKind.Date && fractionalDay.IsZero)
        {
            return new XlsxTemporalConversionResult(
                XlsxNumberFormatKind.Date,
                rawValue,
                date.ToString(
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture),
                issue
            );
        }

        return new XlsxTemporalConversionResult(
            XlsxNumberFormatKind.DateTime,
            rawValue,
            date.ToDateTime(time).ToString(
                "yyyy-MM-dd'T'HH:mm:ss.ffffff",
                CultureInfo.InvariantCulture),
            issue
        );
    }

    private static XlsxTemporalConversionIssue ParseSerial(
        string rawValue,
        out BigInteger numerator,
        out BigInteger denominator)
    {
        numerator = BigInteger.Zero;
        denominator = BigInteger.One;

        if (rawValue.Length > MaxSerialTextLength)
        {
            return XlsxTemporalConversionIssue.UnsupportedNumericRepresentation;
        }

        if (!ExactNumber.TryParse(rawValue, out var number))
        {
            return XlsxTemporalConversionIssue.InvalidNumericValue;
        }

        if (number.Sign == 0)
        {
            return XlsxTemporalConversionIssue.None;
        }

        if (number.Order is < -MaxAbsoluteDecimalOrder or > MaxAbsoluteDecimalOrder)
        {
            return XlsxTemporalConversionIssue.UnsupportedNumericRepresentation;
        }

        var mantissa = number.Source.AsSpan(
            number.Start,
            number.End - number.Start
        );

        Span<char> digits = stackalloc char[mantissa.Length];

        var digitCount = 0;

        foreach (var character in mantissa)
        {
            if (character != '.')
            {
                digits[digitCount++] = character;
            }
        }

        numerator = BigInteger.Parse(
            digits[..digitCount],
            NumberStyles.None,
            CultureInfo.InvariantCulture) * number.Sign;

        var scale = digitCount - (int)number.Order;

        if (scale > 0)
        {
            denominator = BigInteger.Pow(10, scale);
        }
        else if (scale < 0)
        {
            numerator *= BigInteger.Pow(10, -scale);
        }

        return XlsxTemporalConversionIssue.None;
    }

    private static BigInteger RoundMicroseconds(
        BigInteger scaledNumerator,
        BigInteger denominator,
        out bool exact)
    {
        var result = BigInteger.DivRem(
            scaledNumerator,
            denominator,
            out var remainder
        );

        exact = remainder.IsZero;

        var comparison = (BigInteger.Abs(remainder) * 2).CompareTo(denominator);

        if (comparison > 0 || (comparison == 0 && !result.IsEven))
        {
            result += scaledNumerator.Sign;
        }

        return result;
    }

    private static bool PreservesExcelNumber(
        string rawValue,
        BigInteger roundedMicroseconds)
    {
        if (roundedMicroseconds.IsZero)
        {
            return false;
        }

        if (!double.TryParse(
                rawValue,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var original)
            || !double.IsFinite(original)
            || Math.Sign(original) != roundedMicroseconds.Sign)
        {
            return false;
        }

        var magnitude = Math.Abs(original);
        var microseconds = BigInteger.Abs(roundedMicroseconds);

        var lower = CompareToMidpoint(
            microseconds,
            Math.BitDecrement(magnitude),
            magnitude
        );

        var upper = CompareToMidpoint(
            microseconds,
            magnitude,
            Math.BitIncrement(magnitude)
        );

        var bits = BitConverter.DoubleToInt64Bits(magnitude);
        var even = (bits & 1) == 0;

        return (lower > 0 || (lower == 0 && even)) && (upper < 0 || (upper == 0 && even));
    }

    private static int CompareToMidpoint(
        BigInteger microseconds,
        double left,
        double right)
    {
        var (leftSignificand, leftExponent) = GetBinaryParts(left);
        var (rightSignificand, rightExponent) = GetBinaryParts(right);

        var exponent = Math.Min(leftExponent, rightExponent);

        var midpointSignificand =
            (leftSignificand << (leftExponent - exponent))
            + (rightSignificand << (rightExponent - exponent));

        exponent--;

        var scaledMidpoint = midpointSignificand * MicrosecondsPerDay;

        return exponent >= 0
            ? microseconds.CompareTo(scaledMidpoint << exponent)
            : (microseconds << -exponent).CompareTo(scaledMidpoint);
    }

    private static (BigInteger Significand, int Exponent) GetBinaryParts(double value)
    {
        var bits = (ulong)BitConverter.DoubleToInt64Bits(value);

        var exponent = (int)((bits >> 52) & 0x7FF);
        var significand = bits & 0x000F_FFFF_FFFF_FFFFUL;

        if (exponent == 0)
        {
            return (significand, -1074);
        }

        significand |= 1UL << 52;

        return (significand, exponent - 1023 - 52);
    }

    private static XlsxTemporalConversionResult Failure(
        XlsxNumberFormatKind kind,
        string rawValue,
        XlsxTemporalConversionIssue issue)
    {
        return new XlsxTemporalConversionResult(
            kind,
            rawValue,
            null,
            issue
        );
    }
}
