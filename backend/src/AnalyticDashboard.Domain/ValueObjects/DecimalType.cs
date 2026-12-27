using System.Globalization;
using System.Text.RegularExpressions;

namespace AnalyticDashboard.Domain.ValueObjects;

public readonly partial record struct DecimalType(int Precision, int Scale)
{
    public const int MaxPrecision = 38;

    public static bool TryParse(string? type, out DecimalType result)
    {
        result = default;
        if (type is null || type.Length > 64 || !type.TrimStart().StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var match = Declaration().Match(type);
        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var precision)
            || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var scale)
            || precision is < 1 or > MaxPrecision || scale > precision)
        {
            return false;
        }

        result = new DecimalType(precision, scale);
        return true;
    }

    public override string ToString() => FormattableString.Invariant($"DECIMAL({Precision},{Scale})");

    [GeneratedRegex(@"\A\s*DECIMAL\s*\(\s*([0-9]+)\s*,\s*([0-9]+)\s*\)\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();
}
