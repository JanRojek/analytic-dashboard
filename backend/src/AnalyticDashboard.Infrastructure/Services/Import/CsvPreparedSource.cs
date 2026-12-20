using System.Security.Cryptography;
using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed record CsvPreparedSource(
    CsvUtf8Source Source,
    CsvStructuralDiagnostics Diagnostics,
    CsvRepairSummary RepairSummary,
    long ExpectedRowCount,
    string? Terminator,
    bool NormalizedTerminators = false
)
{
    public string Path => Source.Path;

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

        // Keep digests of the prepared data compatible with files written before generated preambles.
        if (Source.HasGeneratedPreamble)
        {
            stream.Position = Encoding.UTF8.Preamble.Length;
        }

        var hash = await SHA256.HashDataAsync(stream, cancellationToken);

        return Convert.ToHexString(hash);
    }
}
