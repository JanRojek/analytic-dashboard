namespace AnalyticDashboard.Domain.ValueObjects;

public static class XlsxTextValue
{
    public static bool HasInvalidText(string value)
    {
        if (value.Contains('\0'))
        {
            return true;
        }

        var remaining = value.AsSpan();

        while (true)
        {
            var index = remaining.IndexOfAnyInRange('\uD800', '\uDFFF');

            if (index < 0)
            {
                return false;
            }

            if (index + 1 == remaining.Length
                || !char.IsSurrogatePair(remaining[index], remaining[index + 1]))
            {
                return true;
            }

            remaining = remaining[(index + 2)..];
        }
    }
}
