using System.Globalization;
using System.Numerics;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class NumericConversion
{
    public static bool IsIntegerType(string type) =>
        type is "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT"
            or "UTINYINT" or "USMALLINT" or "UINTEGER" or "UBIGINT";

    public static bool IsNumeric(string type) =>
        IsIntegerType(type) || type is "FLOAT" or "DOUBLE" || DecimalType.TryParse(type, out _);

    public static bool TryBoolean(string source, out bool value)
    {
        switch (source.Trim().ToLowerInvariant())
        {
            case "true" or "t" or "y" or "yes":
                value = true;
                return true;
            case "false" or "f" or "n" or "no":
                value = false;
                return true;
            default:
                return IsNumericBoolean(source, out value);
        }
    }

    public static bool IsNumericBoolean(string source, out bool value)
    {
        var issue = Check(source, "BIGINT", out var integer);
        value = integer == "1";
        return issue is null && integer is "0" or "1";
    }

    public static NumericIssue? Check(string source, string type, out string? normalized)
    {
        normalized = null;
        if (!ExactNumber.TryParse(source, out var exact))
        {
            return NumericIssue.TypeMismatch;
        }

        if (IsIntegerType(type))
        {
            return CheckInteger(exact, type, out normalized);
        }

        if (DecimalType.TryParse(type, out var decimalType))
        {
            return CheckDecimal(exact, decimalType, out normalized);
        }

        var issue = CheckFloatingPoint(exact, type, out var number);
        if (issue is null)
        {
            normalized = type == "FLOAT"
                ? ((float)number).ToString("R", CultureInfo.InvariantCulture)
                : number.ToString("R", CultureInfo.InvariantCulture);
        }

        return issue;
    }

    public static NumericIssue? CheckDecimal(ExactNumber exact, DecimalType type, out string? normalized)
    {
        normalized = null;
        if (exact.Order > type.Precision - type.Scale)
        {
            return NumericIssue.NumericOutOfRange;
        }

        if (!exact.TryGetDecimalDigits(out _, out var scale) || scale > type.Scale)
        {
            return NumericIssue.NumericPrecisionLoss;
        }

        normalized = exact.FormatDecimal(type.Scale);
        return null;
    }

    public static NumericIssue? CheckExcelNumber(string source, string type, out string? normalized)
    {
        if (IsIntegerType(type))
        {
            return Check(source, type, out normalized);
        }

        normalized = null;
        if (!ExactNumber.TryParse(source, out var exact))
        {
            return NumericIssue.TypeMismatch;
        }

        if (DecimalType.TryParse(type, out var decimalType)
            && CheckDecimal(exact, decimalType, out normalized) is null)
        {
            return null;
        }

        // Excel serializes binary64. Only that source representation may use G17.
        var issue = CheckFloatingPoint(exact, "DOUBLE", out var excel, excelSource: true);
        if (type == "FLOAT" && !float.IsFinite((float)excel))
        {
            return NumericIssue.NumericOutOfRange;
        }

        if (issue is not null)
        {
            return issue;
        }

        var canonical = excel.ToString("R", CultureInfo.InvariantCulture);
        if (type == "DOUBLE")
        {
            normalized = canonical;
            return null;
        }

        if (type == "FLOAT" && BitConverter.DoubleToInt64Bits((float)excel) == BitConverter.DoubleToInt64Bits(excel))
        {
            normalized = ((float)excel).ToString("R", CultureInfo.InvariantCulture);
            return null;
        }

        // An integer must match its original digits, even when R uses an exponent.
        return Check(double.IsInteger(excel) ? source : canonical, type, out normalized);
    }

    public static NumericIssue? CheckFloatingPoint(
        ExactNumber exact,
        string type,
        out double number,
        bool excelSource = false)
    {
        var culture = CultureInfo.InvariantCulture;
        var single = type == "FLOAT";
        if (single)
        {
            if (!float.TryParse(exact.Source, NumberStyles.Float, culture, out var value))
            {
                number = 0;
                return NumericIssue.TypeMismatch;
            }

            number = value;
        }
        else if (!double.TryParse(exact.Source, NumberStyles.Float, culture, out number))
        {
            return NumericIssue.TypeMismatch;
        }

        if (!double.IsFinite(number))
        {
            return NumericIssue.NumericOutOfRange;
        }

        Span<char> buffer = stackalloc char[32];
        int length;
        if (double.IsInteger(number))
        {
            if (Math.Abs(number) > 9007199254740992d)
            {
                return exact.Matches(new BigInteger(number).ToString(culture))
                    ? null : NumericIssue.NumericPrecisionLoss;
            }

            ((long)number).TryFormat(buffer, out length, provider: culture);
            return exact.Matches(buffer[..length]) ? null : NumericIssue.NumericPrecisionLoss;
        }

        if (single)
        {
            ((float)number).TryFormat(buffer, out length, "R", culture);
        }
        else
        {
            number.TryFormat(buffer, out length, "R", culture);
        }

        if (exact.Matches(buffer[..length]))
        {
            return null;
        }

        if (excelSource && !single && number.TryFormat(buffer, out length, "G17", culture)
            && exact.Matches(buffer[..length]))
        {
            return null;
        }

        return NumericIssue.NumericPrecisionLoss;
    }

    private static NumericIssue? CheckInteger(ExactNumber exact, string type, out string? normalized)
    {
        normalized = null;
        if (exact.Sign == 0)
        {
            normalized = "0";
            return exact.IsNegativeZero
                ? NumericIssue.NumericPrecisionLoss
                : null;
        }

        if (exact.Order <= 0)
        {
            return NumericIssue.NumericPrecisionLoss;
        }

        if (exact.Order > 20)
        {
            return NumericIssue.NumericOutOfRange;
        }

        Int128 value = 0;
        var digits = 0;
        for (var index = exact.Start; index < exact.End; index++)
        {
            var character = exact.Source[index];
            if (character == '.')
            {
                continue;
            }

            if (digits < exact.Order)
            {
                value = value * 10 + (character - '0');
                digits++;
            }
            else if (character != '0')
            {
                return NumericIssue.NumericPrecisionLoss;
            }
        }

        while (digits++ < exact.Order)
        {
            value *= 10;
        }

        value *= exact.Sign;
        var (bits, unsigned) = type switch
        {
            "TINYINT" => (8, false),
            "SMALLINT" => (16, false),
            "INTEGER" => (32, false),
            "BIGINT" => (64, false),
            "UTINYINT" => (8, true),
            "USMALLINT" => (16, true),
            "UINTEGER" => (32, true),
            "UBIGINT" => (64, true),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };

        var limit = Int128.One << (unsigned ? bits : bits - 1);
        if (value < (unsigned ? 0 : -limit) || value >= limit)
        {
            return NumericIssue.NumericOutOfRange;
        }

        normalized = value.ToString(CultureInfo.InvariantCulture);
        return null;
    }
}
