using System.IO.Compression;

using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class XlsxPackageGuard
{
    private const int MaxEntries = 4096;
    private const long MaxExpandedBytes = 1024L * 1024 * 1024;
    private const long MaxPartBytes = 256L * 1024 * 1024;

    internal const long MaxCharactersInPart = 128L * 1024 * 1024;

    public static void Validate(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var stream = File.OpenRead(path);

        if (stream.Length > ImportSessionLimits.MaxXlsxFileBytes)
        {
            throw new XlsxPackageLimitException();
        }

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        Validate(archive, MaxEntries, MaxExpandedBytes, MaxPartBytes, cancellationToken);
    }

    internal static void Validate(
        ZipArchive archive,
        int maxEntries,
        long maxExpandedBytes,
        long maxPartBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (archive.Entries.Count > maxEntries)
        {
            throw new XlsxPackageLimitException();
        }

        var total = 0L;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.Length < 0
                || entry.Length > maxPartBytes
                || entry.Length > maxExpandedBytes - total)
            {
                throw new XlsxPackageLimitException();
            }

            total += entry.Length;
        }
    }
}

internal sealed class XlsxPackageLimitException : Exception
{
    public XlsxPackageLimitException()
        : base("The workbook exceeds the XLSX package size or entry count limit.") { }
}
