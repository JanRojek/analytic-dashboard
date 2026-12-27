namespace AnalyticDashboard.Infrastructure.Services.DuckDb;

internal static class DuckDbPath
{
    // DuckDB passes local paths to Win32. Keep the extended prefix at the native boundary,
    // after storage has resolved and checked the key. Spill files add their own suffixes.
    public static string ForFile(string path) =>
        OperatingSystem.IsWindows() && path.Length >= 260 ? ForNative(path) : path;

    public static string ForSpillDirectory(string path) => ForNative(path);

    private static string ForNative(string path)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path))
        {
            return path;
        }

        var fullPath = Path.GetFullPath(path);
        return fullPath.Length >= 3 && char.IsAsciiLetter(fullPath[0]) && fullPath[1] == ':'
            ? @"\\?\" + fullPath
            : fullPath;
    }
}
