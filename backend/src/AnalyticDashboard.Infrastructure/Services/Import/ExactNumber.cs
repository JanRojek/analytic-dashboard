using System.Globalization;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal readonly record struct ExactNumber(
    int Sign,
    long Order,
    string Source,
    int Start,
    int End)
{
    private readonly record struct Parts(int Sign, long Order, int Start, int End);

    public static bool TryParse(string source, out ExactNumber number)
    {
        if (TryParseParts(source, out var parts))
        {
            number = new ExactNumber(parts.Sign, parts.Order, source, parts.Start, parts.End);
            return true;
        }

        number = default;
        return false;
    }

    private static bool TryParseParts(ReadOnlySpan<char> source, out Parts number)
    {
        number = default;

        var index = 0;
        var end = source.Length;

        while (index < end && char.IsWhiteSpace(source[index]))
        {
            index++;
        }

        while (end > index && char.IsWhiteSpace(source[end - 1]))
        {
            end--;
        }

        if (index == end)
        {
            return false;
        }

        var sign = 1;

        if (source[index] is '+' or '-')
        {
            sign = source[index++] == '-' ? -1 : 1;
        }

        var hasDecimalPoint = false;
        var digits = 0;
        var digitsBeforePoint = 0;
        var leadingZeros = 0;
        var firstNonZero = -1;

        for (; index < end; index++)
        {
            var character = source[index];

            if (character == '.' && !hasDecimalPoint)
            {
                hasDecimalPoint = true;
                continue;
            }

            if (!char.IsAsciiDigit(character))
            {
                break;
            }

            digits++;

            if (!hasDecimalPoint)
            {
                digitsBeforePoint++;
            }

            if (firstNonZero >= 0)
            {
                continue;
            }

            if (character == '0')
            {
                leadingZeros++;
            }
            else
            {
                firstNonZero = index;
            }
        }

        if (digits == 0)
        {
            return false;
        }

        var mantissaEnd = index;
        long exponent = 0;

        if (index < end)
        {
            if (source[index] is not ('e' or 'E')
                || source.Slice(index + 1, end - index - 1).Contains('\0')
                || !long.TryParse(
                    source.Slice(index + 1, end - index - 1),
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out exponent))
            {
                return false;
            }
        }

        if (firstNonZero < 0)
        {
            number = new Parts(0, 0, 0, 0);
            return true;
        }

        try
        {
            var order = checked(exponent + ((long)digitsBeforePoint - leadingZeros));

            number = new Parts(sign, order, firstNonZero, mantissaEnd);

            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    public bool IsNegativeZero => Sign == 0 && Source.AsSpan().TrimStart().StartsWith("-", StringComparison.Ordinal);

    public bool TryGetDecimalDigits(out int integerDigits, out int scale)
    {
        integerDigits = 0;
        scale = 0;
        if (Sign == 0)
        {
            return !IsNegativeZero;
        }

        if (Order is < -DecimalType.MaxPrecision or > DecimalType.MaxPrecision)
        {
            return false;
        }

        var digits = 0;
        var significant = 0;
        for (var index = Start; index < End; index++)
        {
            if (Source[index] == '.')
            {
                continue;
            }

            digits++;
            if (Source[index] != '0')
            {
                significant = digits;
            }
        }

        integerDigits = Math.Max(0, (int)Order);
        scale = Math.Max(0, significant - (int)Order);
        return integerDigits + scale <= DecimalType.MaxPrecision;
    }

    public string FormatDecimal(int scale)
    {
        // The caller has checked the range and scale. Never expand an unchecked exponent.
        Span<char> buffer = stackalloc char[DecimalType.MaxPrecision + 3];
        var start = Sign < 0 ? 1 : 0;
        var integerDigits = Math.Max(1, (int)Order);
        var length = start + integerDigits + (scale == 0 ? 0 : 1 + scale);
        buffer[..length].Fill('0');
        if (Sign < 0)
        {
            buffer[0] = '-';
        }

        if (scale > 0)
        {
            buffer[start + integerDigits] = '.';
        }

        var position = integerDigits - (int)Order;
        for (var index = Start; index < End && position < integerDigits + scale; index++)
        {
            if (Source[index] != '.')
            {
                buffer[start + position + (position >= integerDigits ? 1 : 0)] = Source[index];
                position++;
            }
        }

        return new string(buffer[..length]);
    }

    public bool Matches(ReadOnlySpan<char> candidate) =>
        Source.AsSpan().SequenceEqual(candidate)
        || TryParseParts(candidate, out var other) && CompareTo(other, candidate) == 0;

    public int CompareTo(ExactNumber other) =>
        CompareTo(new Parts(other.Sign, other.Order, other.Start, other.End), other.Source);

    private int CompareTo(Parts other, ReadOnlySpan<char> otherSource)
    {
        if (Sign != other.Sign)
        {
            return Sign.CompareTo(other.Sign);
        }

        if (Sign == 0)
        {
            return 0;
        }

        var orderComparison = Order.CompareTo(other.Order);

        if (orderComparison != 0)
        {
            return Sign * orderComparison;
        }

        var left = Start;
        var right = other.Start;

        while (left < End || right < other.End)
        {
            if (left < End && Source[left] == '.')
            {
                left++;
            }

            if (right < other.End && otherSource[right] == '.')
            {
                right++;
            }

            var leftDigit = left < End
                ? Source[left++] - '0'
                : 0;

            var rightDigit = right < other.End
                ? otherSource[right++] - '0'
                : 0;

            if (leftDigit != rightDigit)
            {
                return Sign * leftDigit.CompareTo(rightDigit);
            }
        }

        return 0;
    }
}
