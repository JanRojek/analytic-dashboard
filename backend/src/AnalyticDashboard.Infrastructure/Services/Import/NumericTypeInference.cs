using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class NumericTypeInference(bool excelSource)
{
    private bool _bigInt = true;
    private bool _unsigned = true;
    private bool _double = true;
    private bool _decimal = true;
    private int _integerDigits;
    private int _scale;

    public bool PrecisionRisk => !_bigInt && !_unsigned && !_double;

    public void Observe(string value)
    {
        var signed = NumericConversion.Check(value, "BIGINT", out _);
        var unsigned = NumericConversion.Check(value, "UBIGINT", out _);
        _bigInt &= signed is null;
        _unsigned &= unsigned is null;
        if (signed == NumericIssue.NumericOutOfRange && unsigned == NumericIssue.NumericOutOfRange)
        {
            _double = false;
        }

        _double = _double && (excelSource
            ? NumericConversion.CheckExcelNumber(value, "DOUBLE", out _) is null
            : NumericConversion.Check(value, "DOUBLE", out _) is null);

        if (!_decimal || !ExactNumber.TryParse(value, out var exact)
            || !exact.TryGetDecimalDigits(out var integerDigits, out var scale))
        {
            _decimal = false;
            return;
        }

        _integerDigits = Math.Max(_integerDigits, integerDigits);
        _scale = Math.Max(_scale, scale);
    }

    public string Suggest()
    {
        if (_bigInt)
        {
            return "BIGINT";
        }

        if (_unsigned)
        {
            return "UBIGINT";
        }

        if (_double)
        {
            return "DOUBLE";
        }

        var precision = _integerDigits + _scale;
        return _decimal && precision is > 0 and <= DecimalType.MaxPrecision
            ? new DecimalType(precision, _scale).ToString()
            : "VARCHAR";
    }
}
