using System.Globalization;
using System.Numerics;

namespace AnalyticDashboard.Infrastructure.Services.DuckDb;

internal readonly record struct ExactSum(BigInteger Units, long Count)
{
    public static ExactSum Read(string sum, long count) =>
        new(BigInteger.Parse(sum.Replace(".", ""), CultureInfo.InvariantCulture), count);

    public ExactSum Add(ExactSum other) => new(Units + other.Units, Count + other.Count);

    public int CompareMean(ExactSum other) =>
        (Units * other.Count).CompareTo(other.Units * Count);

    public (double Value, string? ExactValue, bool IsApproximate) Average(int scale)
    {
        // A terminating quotient of an Int32 row count needs at most 30 extra
        // places. Retain guard digits for the final conversion to binary64.
        const int extraPlaces = 40;
        var quotient = BigInteger.DivRem(Units * BigInteger.Pow(10, extraPlaces), Count, out var remainder);
        var text = Format(quotient, scale + extraPlaces).TrimEnd('0').TrimEnd('.');
        var approximate = !remainder.IsZero;
        return (double.Parse(text, CultureInfo.InvariantCulture), approximate ? null : text, approximate);
    }

    public static string Format(BigInteger units, int scale)
    {
        var digits = BigInteger.Abs(units).ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        var text = scale == 0 ? digits : digits.Insert(digits.Length - scale, ".");
        return units.Sign < 0 ? "-" + text : text;
    }
}
