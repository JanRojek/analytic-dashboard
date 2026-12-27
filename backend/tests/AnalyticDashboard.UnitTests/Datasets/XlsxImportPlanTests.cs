using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.UnitTests.Datasets;

public sealed class XlsxImportPlanTests
{
    private static XlsxImportPlan CreatePreview()
    {
        return new XlsxImportPlan(
            new XlsxImportConfiguration(
                "Sales",
                new XlsxCellRange(4, 6, 2, 3),
                true
            ),
            [
                new("Id", "BIGINT"),
                new("Name", "VARCHAR")
            ]
        );
    }

    [Fact]
    public void Constructor_ShouldRejectMismatchedColumnCount()
    {
        var preview = CreatePreview();

        Assert.Throws<ArgumentException>(() =>
            new XlsxImportPlan(
                preview.Configuration,
                [new("Id", "BIGINT")]
            ));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Validation_ShouldRejectIncorrectRowCount(int rowCount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreatePreview().WithValidation(
                rowCount,
                new string('A', 64)
            ));
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    public void Validation_ShouldRejectInvalidDigest(string digest)
    {
        Assert.Throws<ArgumentException>(() =>
            CreatePreview().WithValidation(2, digest));
    }

    [Fact]
    public void Constructor_ShouldRejectIncompleteValidationEvidence()
    {
        var preview = CreatePreview();

        Assert.Throws<ArgumentException>(() =>
            new XlsxImportPlan(
                preview.Configuration,
                preview.Columns,
                validatedRowCount: 2
            ));

        Assert.Throws<ArgumentException>(() =>
            new XlsxImportPlan(
                preview.Configuration,
                preview.Columns,
                validatedSourceSha256: new string('A', 64)
            ));
    }

    [Fact]
    public void WithTypes_ShouldInvalidatePreviousValidation()
    {
        var validated = CreatePreview().WithValidation(
            2,
            new string('a', 64)
        );

        Assert.Equal(new string('A', 64), validated.ValidatedSourceSha256);

        var modified = validated.WithTypes(["VARCHAR", "VARCHAR"]);

        Assert.Null(modified.ValidatedRowCount);
        Assert.Null(modified.ValidatedSourceSha256);
        Assert.Equal("VARCHAR", modified.Columns[0].Type);
        Assert.True(validated.HasSameColumnNamesAs(modified));
    }

    [Fact]
    public void ManualCorrections_ShouldBeImmutableSortedAndInvalidateValidation()
    {
        XlsxManualCorrection[] corrections = [new(6, 3, ""), new(5, 2, null)];
        var plan = CreatePreview().WithManualCorrections(corrections);
        corrections[0] = new XlsxManualCorrection(5, 3, "changed");

        Assert.Equal(
            new[] { new XlsxManualCorrection(5, 2, null), new XlsxManualCorrection(6, 3, "") },
            plan.ManualCorrections.ToArray()
        );

        var validated = plan.WithValidation(2, new string('A', 64));
        Assert.Equal(plan.ManualCorrections.ToArray(), validated.ManualCorrections.ToArray());

        var typed = validated.WithTypes(["VARCHAR", "VARCHAR"]);
        Assert.Null(typed.ValidatedRowCount);
        Assert.Equal(plan.ManualCorrections.ToArray(), typed.ManualCorrections.ToArray());
        Assert.Equal(plan.ManualCorrections.ToArray(), validated.WithTypes(null).ManualCorrections.ToArray());

        var cleared = validated.WithManualCorrections([]);
        Assert.Empty(cleared.ManualCorrections);
        Assert.Null(cleared.ValidatedRowCount);
        Assert.Null(cleared.ValidatedSourceSha256);
    }

    [Theory]
    [InlineData(4, 2)]
    [InlineData(7, 2)]
    [InlineData(5, 1)]
    [InlineData(5, 4)]
    public void ManualCorrections_ShouldRejectCoordinatesOutsideDataRange(int row, int column)
    {
        Assert.Throws<ArgumentException>(() =>
            CreatePreview().WithManualCorrections([new(row, column, "value")]));
    }

    [Fact]
    public void ManualCorrections_ShouldRejectDuplicatesAndExcessiveSize()
    {
        Assert.Throws<ArgumentException>(() =>
            CreatePreview().WithManualCorrections([new(5, 2, "one"), new(5, 2, "two")]));

        var wideRange = new XlsxImportPlan(
            new XlsxImportConfiguration("Sales", new XlsxCellRange(1, 2000, 1, 1), false),
            [new("Value", "VARCHAR")]
        );

        Assert.Throws<ArgumentException>(() => wideRange.WithManualCorrections(
            Enumerable.Range(1, XlsxImportPlan.MaxManualCorrections + 1)
                .Select(row => new XlsxManualCorrection(row, 1, null))
                .ToArray()));

        var longValue = new string('a', XlsxManualCorrection.MaxReplacementLength);
        Assert.Throws<ArgumentException>(() => wideRange.WithManualCorrections(
            Enumerable.Range(1, 31)
                .Select(row => new XlsxManualCorrection(row, 1, longValue))
                .ToArray()));
    }

    [Fact]
    public void ManualCorrection_ShouldRejectInvalidTextAndCoordinates()
    {
        Assert.Throws<ArgumentException>(() => new XlsxManualCorrection(1, 1, "bad\0text"));
        Assert.Throws<ArgumentException>(() => new XlsxManualCorrection(1, 1, "\uD800"));
        Assert.Throws<ArgumentException>(() => new XlsxManualCorrection(
            1, 1, new string('a', XlsxManualCorrection.MaxReplacementLength + 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XlsxManualCorrection(0, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XlsxManualCorrection(1, XlsxCellRange.MaxColumns + 1, null));
        Assert.Equal("😀", new XlsxManualCorrection(1, 1, "😀").Replacement);
    }
}
