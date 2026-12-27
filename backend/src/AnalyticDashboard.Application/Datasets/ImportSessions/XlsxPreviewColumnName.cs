namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public static class XlsxPreviewColumnName
{
    public const int MaxLength = 255;

    public static bool IsValid(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || name.Length > MaxLength
            || name.Any(char.IsControl))
        {
            return false;
        }

        for (var index = 0; index < name.Length; index++)
        {
            if (!char.IsSurrogate(name[index]))
            {
                continue;
            }

            if (!char.IsSurrogatePair(name, index))
            {
                return false;
            }

            index++;
        }

        return true;
    }
}
