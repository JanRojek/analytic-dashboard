using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class NumericConversionTests
{
    [Theory]
    [InlineData("TINYINT", "-128", "127", "-129", "128")]
    [InlineData("SMALLINT", "-32768", "32767", "-32769", "32768")]
    [InlineData("INTEGER", "-2147483648", "2147483647", "-2147483649", "2147483648")]
    [InlineData("BIGINT", "-9223372036854775808", "9223372036854775807", "-9223372036854775809", "9223372036854775808")]
    [InlineData("UTINYINT", "0", "255", "-1", "256")]
    [InlineData("USMALLINT", "0", "65535", "-1", "65536")]
    [InlineData("UINTEGER", "0", "4294967295", "-1", "4294967296")]
    [InlineData("UBIGINT", "0", "18446744073709551615", "-1", "18446744073709551616")]
    public void IntegerBounds(string type, string min, string max, string below, string above)
    {
        Assert.Null(NumericConversion.Check(min, type, out _));
        Assert.Null(NumericConversion.Check(max, type, out _));
        Assert.Equal(NumericIssue.NumericOutOfRange, NumericConversion.Check(below, type, out _));
        Assert.Equal(NumericIssue.NumericOutOfRange, NumericConversion.Check(above, type, out _));
    }

    [Theory]
    [InlineData("138.1600342", "INTEGER")]
    [InlineData("2.5", "BIGINT")]
    [InlineData("-1.5", "BIGINT")]
    [InlineData("0.1", "UTINYINT")]
    [InlineData("1.2e-1", "SMALLINT")]
    [InlineData("-0.0", "INTEGER")]
    [InlineData("9007199254740993", "DOUBLE")]
    [InlineData("9.007199254740993e15", "DOUBLE")]
    [InlineData("16777217", "FLOAT")]
    [InlineData("9223372036854775807", "DOUBLE")]
    [InlineData("18446744073709551615", "DOUBLE")]
    [InlineData("340282366920938463463374607431768211457", "DOUBLE")]
    [InlineData("1.234567890123456789", "DOUBLE")]
    [InlineData("0.10000000000000001", "DOUBLE")]
    [InlineData("0.100000001", "FLOAT")]
    [InlineData("1e309", "DOUBLE")]
    [InlineData("1e-350", "DOUBLE")]
    [InlineData("1e-50", "FLOAT")]
    [InlineData("1e1000000000", "INTEGER")]
    [InlineData("1e-1000000000", "DOUBLE")]
    [InlineData("NaN", "DOUBLE")]
    [InlineData("Infinity", "FLOAT")]
    [InlineData("-Infinity", "DOUBLE")]
    public void LossyOrInvalidValuesAreRejected(string value, string type)
    {
        Assert.NotNull(NumericConversion.Check(value, type, out _));
    }

    [Theory]
    [InlineData("12.0", "INTEGER", "12")]
    [InlineData("1.2e1", "INTEGER", "12")]
    [InlineData("9.007199254740993e15", "BIGINT", "9007199254740993")]
    [InlineData("9007199254740994", "DOUBLE", "9007199254740994")]
    [InlineData("16777218", "FLOAT", "16777218")]
    [InlineData("340282366920938463463374607431768211456", "DOUBLE", "3.402823669209385E+38")]
    [InlineData("1e-1", "DOUBLE", "0.1")]
    [InlineData("0.1", "FLOAT", "0.1")]
    [InlineData("-0.0", "DOUBLE", "-0")]
    public void ExactOrRoundTripValuesAreAccepted(string value, string type, string expected)
    {
        Assert.Null(NumericConversion.Check(value, type, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("FLOAT", "16777215", true)]
    [InlineData("FLOAT", "16777216", true)]
    [InlineData("FLOAT", "16777217", false)]
    [InlineData("DOUBLE", "9007199254740991", true)]
    [InlineData("DOUBLE", "9007199254740992", true)]
    [InlineData("DOUBLE", "9007199254740993", false)]
    [InlineData("DOUBLE", "5e-324", true)]
    [InlineData("FLOAT", "1e-45", true)]
    [InlineData("DOUBLE", "1e-324", false)]
    [InlineData("FLOAT", "1e-46", false)]
    [InlineData("DOUBLE", "1e9223372036854775807", false)]
    [InlineData("DOUBLE", "1e-9223372036854775808", false)]
    [InlineData("DOUBLE", "1e2\0", false)]
    [InlineData("DOUBLE", "−1.0", false)]
    [InlineData("DOUBLE", "1_000", false)]
    [InlineData("DOUBLE", "1,5", false)]
    [InlineData("DOUBLE", "１２", false)]
    [InlineData("DOUBLE", "1.5e+00000000000000000000", true)]
    public void Check_ShouldPreservePrecisionAtBoundaries(string type, string source, bool accepted)
    {
        Assert.Equal(accepted, NumericConversion.Check(source, type, out _) is null);
    }

    [Fact]
    public void Check_ShouldHandleLongMantissasWithoutUnboundedIntegerArithmetic()
    {
        var zeros = new string('0', 100_000);
        Assert.Null(NumericConversion.Check("1." + zeros, "BIGINT", out _));
        Assert.NotNull(NumericConversion.Check("1." + zeros + "1", "DOUBLE", out _));
        Assert.NotNull(NumericConversion.Check("1e" + new string('9', 100_000), "DOUBLE", out _));
    }

    [Theory]
    [InlineData("DECIMAL(1,0)", "-9", "-9")]
    [InlineData("DECIMAL(1,0)", "10", null)]
    [InlineData("DECIMAL(10,2)", "123.456", null)]
    [InlineData("DECIMAL(10,2)", "123.4500", "123.45")]
    [InlineData("DECIMAL(10,2)", " -01.23E+2 ", "-123.00")]
    [InlineData("DECIMAL(10,2)", "+.5", "0.50")]
    [InlineData("DECIMAL(10,2)", "-0.00", null)]
    [InlineData("DECIMAL(10,2)", "", null)]
    [InlineData("DECIMAL(10,2)", "NaN", null)]
    [InlineData("DECIMAL(10,2)", "Infinity", null)]
    [InlineData("DECIMAL(10,3)", "1.2e-2", "0.012")]
    [InlineData("DECIMAL(38,0)", "99999999999999999999999999999999999999", "99999999999999999999999999999999999999")]
    [InlineData("DECIMAL(38,0)", "1e38", null)]
    [InlineData("DECIMAL(38,38)", "1e-38", "0.00000000000000000000000000000000000001")]
    [InlineData("DECIMAL(38,38)", "-1e-39", null)]
    [InlineData("DECIMAL(38,38)", "1e-9223372036854775808", null)]
    [InlineData("DECIMAL(38,0)", "1e9223372036854775807", null)]
    public void DecimalConversion_ShouldNeverRound(string type, string source, string? expected)
    {
        var issue = NumericConversion.Check(source, type, out var actual);
        Assert.Equal(expected is null, issue is not null);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DecimalConversion_ShouldBoundExpansionOfLongMantissas()
    {
        var zeros = new string('0', 100_000);
        Assert.Null(NumericConversion.Check("123" + zeros + "e-100000", "DECIMAL(5,2)", out var actual));
        Assert.Equal("123.00", actual);
        Assert.NotNull(NumericConversion.Check("123." + zeros + "1", "DECIMAL(5,2)", out _));
    }
}
