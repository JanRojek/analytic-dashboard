using System.IO.Compression;

using AnalyticDashboard.Infrastructure.Services.Import;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class XlsxPackageGuardTests
{
    [Theory]
    [InlineData(2, 24, 8)]
    [InlineData(3, 23, 8)]
    [InlineData(3, 24, 7)]
    public void Validate_ShouldRejectExceededPackageLimits(int entries, long expandedBytes, long partBytes)
    {
        using var stream = CreateArchive();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        Assert.Throws<XlsxPackageLimitException>(() => XlsxPackageGuard.Validate(
            archive,
            entries,
            expandedBytes,
            partBytes,
            CancellationToken.None
        ));
    }

    [Fact]
    public void Validate_ShouldAcceptPackageAtLimits()
    {
        using var stream = CreateArchive();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        XlsxPackageGuard.Validate(archive, 3, 24, 8, CancellationToken.None);
    }

    [Fact]
    public void Validate_ShouldRespectCancellation()
    {
        using var stream = CreateArchive();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => XlsxPackageGuard.Validate(
            archive,
            3,
            24,
            8,
            cancellation.Token
        ));
    }

    private static MemoryStream CreateArchive()
    {
        var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < 3; index++)
            {
                using var entry = archive.CreateEntry($"part{index}.xml").Open();
                entry.Write(new byte[8]);
            }
        }

        stream.Position = 0;
        return stream;
    }
}
