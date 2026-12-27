using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class XlsxPreviewColumnInference
{
    private XlsxPreviewColumnKind _kind;
    private int _issueCellCount;
    private readonly NumericTypeInference _numbers = new(excelSource: true);

    public void Observe(XlsxInterpretedCell? cell)
    {
        if (cell is null || cell.SourceValue.Kind == XlsxCellValueKind.Blank)
        {
            return;
        }

        if (cell.HasIssue)
        {
            _issueCellCount++;
            return;
        }

        var kind = GetKind(cell);

        if (kind == XlsxPreviewColumnKind.Unknown)
        {
            _issueCellCount++;
            return;
        }

        if (kind == XlsxPreviewColumnKind.Number)
        {
            _numbers.Observe(cell.SourceValue.Value!);
        }

        _kind = MergeKinds(_kind, kind);
    }

    public XlsxPreviewColumn Build(int column, string name, bool headerNameChanged)
    {
        var numericPrecisionRisk = _kind == XlsxPreviewColumnKind.Number && _numbers.PrecisionRisk;

        var type = _kind switch
        {
            XlsxPreviewColumnKind.Number => _numbers.Suggest(),
            XlsxPreviewColumnKind.Boolean => "BOOLEAN",
            XlsxPreviewColumnKind.Date => "DATE",
            XlsxPreviewColumnKind.DateTime => "TIMESTAMP",
            XlsxPreviewColumnKind.Time => "TIME",
            XlsxPreviewColumnKind.DateTimeWithTimeZone => "TIMESTAMPTZ",
            XlsxPreviewColumnKind.Duration => "BIGINT",
            _ => "VARCHAR"
        };

        return new XlsxPreviewColumn(
            column,
            new ImportColumnDefinition(name, type),
            _kind,
            _issueCellCount,
            numericPrecisionRisk,
            headerNameChanged
        );
    }

    private static XlsxPreviewColumnKind GetKind(XlsxInterpretedCell cell)
    {
        if (cell.TemporalValue is { } temporal)
        {
            if (temporal.CandidateValue is null)
            {
                return XlsxPreviewColumnKind.Unknown;
            }

            return temporal.Kind switch
            {
                XlsxNumberFormatKind.Date => XlsxPreviewColumnKind.Date,
                XlsxNumberFormatKind.DateTime when temporal.OriginalUtcOffset is not null
                    => XlsxPreviewColumnKind.DateTimeWithTimeZone,
                XlsxNumberFormatKind.DateTime => XlsxPreviewColumnKind.DateTime,
                XlsxNumberFormatKind.Time => XlsxPreviewColumnKind.Time,
                XlsxNumberFormatKind.Duration => XlsxPreviewColumnKind.Duration,
                _ => XlsxPreviewColumnKind.Unknown
            };
        }

        return cell.SourceValue.Kind switch
        {
            XlsxCellValueKind.Text => XlsxPreviewColumnKind.Text,
            XlsxCellValueKind.Number => XlsxPreviewColumnKind.Number,
            XlsxCellValueKind.Boolean => XlsxPreviewColumnKind.Boolean,
            _ => XlsxPreviewColumnKind.Unknown
        };
    }

    private static XlsxPreviewColumnKind MergeKinds(
        XlsxPreviewColumnKind current,
        XlsxPreviewColumnKind observed)
    {
        if (current == XlsxPreviewColumnKind.Unknown || current == observed)
        {
            return observed;
        }

        if ((current is XlsxPreviewColumnKind.Date or XlsxPreviewColumnKind.DateTime)
            && (observed is XlsxPreviewColumnKind.Date or XlsxPreviewColumnKind.DateTime))
        {
            return XlsxPreviewColumnKind.DateTime;
        }

        return XlsxPreviewColumnKind.Mixed;
    }
}
