namespace AnalyticDashboard.Infrastructure.Services.Import;

public static class XlsxNumberFormatClassifier
{
    public static XlsxNumberFormatKind ClassifyBuiltIn(uint formatId)
    {
        return formatId switch
        {
            <= 13 or >= 37 and <= 44 or 48
                => XlsxNumberFormatKind.Number,

            <= 17
                => XlsxNumberFormatKind.Date,

            <= 21 or 45 or 47
                => XlsxNumberFormatKind.Time,

            22 => XlsxNumberFormatKind.DateTime,

            46 => XlsxNumberFormatKind.Duration,

            49 => XlsxNumberFormatKind.Text,

            >= 27 and <= 31 or 36 or 50 or 51 or 54 or 57 or 58
                => XlsxNumberFormatKind.Date,

            32 or 33
                => XlsxNumberFormatKind.Time,

            >= 59 and <= 62 or >= 67 and <= 70
                => XlsxNumberFormatKind.Number,

            >= 71 and <= 74 or 81
                => XlsxNumberFormatKind.Date,

            75 or 76 or 78 or 80
                => XlsxNumberFormatKind.Time,

            77 => XlsxNumberFormatKind.DateTime,

            79 => XlsxNumberFormatKind.Duration,

            _ => XlsxNumberFormatKind.Unknown
        };
    }
}
