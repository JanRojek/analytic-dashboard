using System.Buffers.Binary;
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

        Assert.Throws<ImportResourceLimitException>(() => XlsxPackageGuard.Validate(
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

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(9)]
    public void Validate_ShouldDetectActualInflatedLength(int declaredLength)
    {
        using var stream = CreateArchive();
        var bytes = stream.ToArray();
        var directory = bytes.AsSpan().IndexOf("PK\u0001\u0002"u8);
        var local = bytes.AsSpan().IndexOf("PK\u0003\u0004"u8);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(directory + 24), declaredLength);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(local + 22), declaredLength);

        using var forged = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => XlsxPackageGuard.Validate(forged, CancellationToken.None));
    }

    [Fact]
    public void Validate_ShouldRejectCorruptedChecksum()
    {
        using var stream = CreateArchive();
        var bytes = stream.ToArray();
        var directory = bytes.AsSpan().IndexOf("PK\u0001\u0002"u8);
        bytes[directory + 16] ^= 1;
        bytes[14] ^= 1;

        using var forged = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => XlsxPackageGuard.Validate(forged, CancellationToken.None));
    }

    [Fact]
    public void Validate_ShouldAcceptExactEntryCountAndRejectOneMore()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < 4096; index++)
            {
                zip.CreateEntry(index.ToString());
            }
        }

        stream.Position = 0;
        XlsxPackageGuard.Validate(stream, CancellationToken.None);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.CreateEntry("extra");
        }

        stream.Position = 0;
        Assert.Throws<ImportResourceLimitException>(() => XlsxPackageGuard.Validate(stream, CancellationToken.None));
    }

    [Theory]
    [InlineData("xl/workbook.xml")]
    [InlineData("XL/Workbook.xml")]
    [InlineData("xl/%77orkbook.xml")]
    [InlineData("xl%2Fworkbook.xml")]
    [InlineData("xl/../workbook.xml")]
    [InlineData("xl\\workbook.xml")]
    public void Validate_ShouldRejectDuplicateOrAmbiguousPartNames(string name)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("xl/workbook.xml");
            zip.CreateEntry(name);
        }

        buffer.Position = 0;
        Assert.Throws<InvalidDataException>(() => XlsxPackageGuard.Validate(buffer, CancellationToken.None));
    }

    [Fact]
    public void Validate_ShouldRejectDisagreementBetweenLocalAndCentralNames()
    {
        using var stream = CreateArchive();
        var bytes = stream.ToArray();
        bytes[30] = (byte)'x';

        using var forged = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => XlsxPackageGuard.Validate(forged, CancellationToken.None));
    }

    [Fact]
    public void Validate_ShouldCountDirectoryEntriesEvenWhenTheDeclaredCountIsFalse()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index <= 4096; index++)
            {
                zip.CreateEntry(index.ToString());
            }
        }

        var bytes = buffer.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(bytes.Length - 14), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(bytes.Length - 12), 1);
        using var forged = new MemoryStream(bytes);
        Assert.Throws<ImportResourceLimitException>(() => XlsxPackageGuard.Validate(forged, CancellationToken.None));
    }

    [Fact]
    public void Validate_ShouldStopDuringInflationAndReleaseSource()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var part = zip.CreateEntry("large.xml", CompressionLevel.NoCompression).Open();
            part.Write(new byte[512 * 1024]);
        }

        using var cancellation = new CancellationTokenSource();
        using var source = new CancelDuringRead(buffer.ToArray(), cancellation);
        Assert.Throws<OperationCanceledException>(() => XlsxPackageGuard.Validate(source, cancellation.Token));
        Assert.True(source.CanRead);
        Assert.True(source.BytesRead < buffer.Length);
    }

    private sealed class CancelDuringRead(byte[] bytes, CancellationTokenSource cancellation) : MemoryStream(bytes)
    {
        public long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            BytesRead += read;
            if (BytesRead >= 64 * 1024)
            {
                cancellation.Cancel();
            }

            return read;
        }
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
