namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record XlsxCellRange
{
    public const int MaxRows = 1048576;
    public const int MaxColumns = 16384;

    public int StartRow { get; }
    public int EndRow { get; }
    public int StartColumn { get; }
    public int EndColumn { get; }

    public XlsxCellRange(int startRow, int endRow, int startColumn, int endColumn)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(startRow, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endRow, MaxRows);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(startRow, MaxRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(endRow, 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(startColumn, MaxColumns);
        ArgumentOutOfRangeException.ThrowIfLessThan(endColumn, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(startColumn, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endColumn, MaxColumns);

        if (startRow > endRow)
        {
            throw new ArgumentException("Start row must be less than or equal to end row");
        }

        if (startColumn > endColumn)
        {
            throw new ArgumentException("Start column must be less than or equal to end column");
        }

        StartRow = startRow;
        EndRow = endRow;
        StartColumn = startColumn;
        EndColumn = endColumn;
    }

    public int RowCount => EndRow - StartRow + 1;
    public int ColumnCount => EndColumn - StartColumn + 1;
}
