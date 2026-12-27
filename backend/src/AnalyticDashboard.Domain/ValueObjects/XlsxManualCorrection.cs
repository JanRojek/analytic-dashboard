namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record XlsxManualCorrection
{
    public const int MaxReplacementLength = 32_767;

    public int Row { get; }

    public int Column { get; }

    public string? Replacement { get; }

    public XlsxManualCorrection(int row, int column, string? replacement)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(row, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(row, XlsxCellRange.MaxRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(column, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(column, XlsxCellRange.MaxColumns);

        if (replacement is not null
            && (replacement.Length > MaxReplacementLength || XlsxTextValue.HasInvalidText(replacement)))
        {
            throw new ArgumentException("Invalid cell replacement.", nameof(replacement));
        }

        Row = row;
        Column = column;
        Replacement = replacement;
    }
}
