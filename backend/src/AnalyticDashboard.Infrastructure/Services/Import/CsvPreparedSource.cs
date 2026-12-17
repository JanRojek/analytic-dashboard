using System.Security.Cryptography;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed record CsvPreparedSource(
    string Path,
    CsvStructuralDiagnostics Diagnostics,
    CsvRepairSummary RepairSummary,
    long ExpectedRowCount,
    bool NormalizedTerminators = false
)
{
    public async Task<string> ComputeContentSha256Async(CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

        var hash = await SHA256.HashDataAsync(stream, cancellationToken);

        return Convert.ToHexString(hash);
    }
}
