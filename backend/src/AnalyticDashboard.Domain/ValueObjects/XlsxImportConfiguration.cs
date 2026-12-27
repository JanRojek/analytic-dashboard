using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record XlsxImportConfiguration : IImportConfiguration
{
    public string SheetName { get; }
    public XlsxCellRange Range { get; }
    public bool HasHeader { get; }

    public bool SupportsSourceFormat(ImportSourceFormat sourceFormat)
    {
        return sourceFormat == ImportSourceFormat.Xlsx;
    }

    public XlsxImportConfiguration(string sheetName, XlsxCellRange range,  bool hasHeader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sheetName);

        ArgumentNullException.ThrowIfNull(range);

        if (range.ColumnCount > ImportColumnSchema.MaxColumns)
        {
            throw new ArgumentOutOfRangeException(
                nameof(range),
                $"The import range cannot exceed {ImportColumnSchema.MaxColumns} columns."
            );
        }

        SheetName = sheetName;
        Range = range;
        HasHeader = hasHeader;
    }
}
