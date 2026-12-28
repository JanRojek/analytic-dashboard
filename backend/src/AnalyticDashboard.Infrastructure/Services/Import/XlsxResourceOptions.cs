using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxResourceOptions
{
    public int MaxSharedStrings { get; set; } = 2_000_000;
    public long MaxSharedStringUnits { get; set; } = 64L * 1024 * 1024;
    public int MaxCellTextUnits { get; set; } = 32_767;
    public long MaxMetadataPartBytes { get; set; } = 16L * 1024 * 1024;
    public long MaxImportCells { get; set; } = 32_000_000;
    public long MaxExpandedTextBytes { get; set; } = 256L * 1024 * 1024;

    internal bool IsValid() =>
        MaxSharedStrings > 0 && MaxSharedStringUnits > 0
        && MaxCellTextUnits is > 0 and <= XlsxManualCorrection.MaxReplacementLength
        && MaxMetadataPartBytes > 0 && MaxImportCells > 0 && MaxExpandedTextBytes > 0;

    internal void CheckRange(XlsxImportConfiguration configuration)
    {
        var range = configuration.Range;
        var rows = range.RowCount - (configuration.HasHeader ? 1 : 0);
        var cells = (long)rows * range.ColumnCount;
        if (cells > MaxImportCells)
        {
            throw new ImportResourceLimitException("XLSX import range", "cells",
                MaxImportCells, cells, configuration.SheetName);
        }
    }

    internal void CheckCellText(long units, string? sheet)
    {
        if (units > MaxCellTextUnits)
        {
            throw new ImportResourceLimitException("XLSX cell text", "UTF-16 units",
                MaxCellTextUnits, units, sheet);
        }
    }
}
