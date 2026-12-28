using System.Security.Cryptography;

using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class XlsxSourceSnapshot
{
    public static string CopyAndHash(
        string sourcePath,
        string snapshotPath,
        CancellationToken cancellationToken)
    {
        using var source = File.OpenRead(sourcePath);

        if (source.Length > ImportSessionLimits.MaxXlsxFileBytes)
        {
            throw new ImportResourceLimitException(
                "XLSX source snapshot", "bytes", ImportSessionLimits.MaxXlsxFileBytes, source.Length);
        }

        using var snapshot = new FileStream(snapshotPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var total = 0L;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var read = source.Read(buffer);

            if (read == 0)
            {
                break;
            }

            total += read;

            if (total > ImportSessionLimits.MaxXlsxFileBytes)
            {
                throw new ImportResourceLimitException(
                    "XLSX source snapshot", "bytes", ImportSessionLimits.MaxXlsxFileBytes, total);
            }

            snapshot.Write(buffer.AsSpan(0, read));
            hash.AppendData(buffer.AsSpan(0, read));
        }

        cancellationToken.ThrowIfCancellationRequested();

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
