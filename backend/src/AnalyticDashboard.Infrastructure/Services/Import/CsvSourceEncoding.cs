using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvSourceEncoding
{
    private const int DetectionBytes = 64 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    public static async Task<CsvFileEncoding> DetectAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(sourcePath);

        var buffer = new byte[DetectionBytes];
        var count = await stream.ReadAtLeastAsync(
            buffer,
            buffer.Length,
            throwOnEndOfStream: false,
            cancellationToken: cancellationToken
        );

        RejectUnsupportedBom(buffer.AsSpan(0, count));

        try
        {
            StrictUtf8.GetDecoder().GetCharCount(buffer, 0, count, flush: false);

            return CsvFileEncoding.Utf8;
        }
        catch (DecoderFallbackException)
        {
            return CsvFileEncoding.Windows1250;
        }
    }

    public static async Task<string> PrepareUtf8Async(
        string sourcePath,
        string workspacePath,
        CsvFileEncoding encoding,
        CancellationToken cancellationToken)
    {
        await using var source = File.OpenRead(sourcePath);

        var prefix = new byte[4];
        var count = await source.ReadAtLeastAsync(
            prefix,
            prefix.Length,
            throwOnEndOfStream: false,
            cancellationToken: cancellationToken
        );

        RejectUnsupportedBom(prefix.AsSpan(0, count));

        if (encoding == CsvFileEncoding.Utf8)
        {
            return sourcePath;
        }

        if (prefix.AsSpan(0, count).StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.UnsupportedEncoding,
                "The file has a UTF-8 BOM. Select UTF-8 encoding."
            );
        }

        source.Position = 0;

        var windows1250 = CodePagesEncodingProvider.Instance.GetEncoding(
            1250,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback
        )!;

        var destinationPath = Path.Combine(workspacePath, "utf8.csv");

        using var reader = new StreamReader(
            source,
            windows1250,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 64 * 1024
        );

        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

        await using var writer = new StreamWriter(destination, StrictUtf8);
        var chars = new char[64 * 1024];

        int read;

        while ((read = await reader.ReadAsync(chars.AsMemory(), cancellationToken)) > 0)
        {
            await writer.WriteAsync(chars.AsMemory(0, read), cancellationToken);
        }

        await writer.FlushAsync(cancellationToken);

        return destinationPath;
    }

    private static void RejectUnsupportedBom(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith(new byte[] { 0xFF, 0xFE })
            || prefix.StartsWith(new byte[] { 0xFE, 0xFF })
            || prefix.StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.UnsupportedEncoding,
                "UTF-16 and UTF-32 CSV files are not supported. Use UTF-8 or Windows-1250."
            );
        }
    }
}
