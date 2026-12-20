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

        var bom = DetectBom(buffer.AsSpan(0, count));

        if (bom is not null)
        {
            return bom.Value;
        }

        try
        {
            StrictUtf8.GetDecoder().GetCharCount(buffer, 0, count, flush: count < buffer.Length);

            return CsvFileEncoding.Utf8;
        }
        catch (DecoderFallbackException)
        {
            return CsvFileEncoding.Windows1250;
        }
    }

    public static async Task<StreamReader> OpenReaderAsync(
        string sourcePath,
        CsvFileEncoding encoding,
        CancellationToken cancellationToken)
    {
        var source = File.OpenRead(sourcePath);

        try
        {
            var prefix = new byte[4];
            var count = await source.ReadAtLeastAsync(
                prefix,
                prefix.Length,
                throwOnEndOfStream: false,
                cancellationToken: cancellationToken
            );

            var bom = DetectBom(prefix.AsSpan(0, count));

            if (bom is not null && bom != encoding)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.UnsupportedEncoding,
                    $"The file has a {bom} BOM. Select the matching encoding."
                );
            }

            source.Position = bom switch
            {
                CsvFileEncoding.Utf8 => 3,
                CsvFileEncoding.Utf16Le or CsvFileEncoding.Utf16Be => 2,
                _ => 0
            };

            return new StreamReader(
                source,
                GetEncoding(encoding),
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 64 * 1024
            );
        }
        catch
        {
            await source.DisposeAsync();
            throw;
        }
    }

    public static async Task<CsvUtf8Source> PrepareUtf8Async(
        string sourcePath,
        string workspacePath,
        DelimitedTextImportConfiguration configuration,
        CancellationToken cancellationToken,
        bool writePreamble = true)
    {
        using var reader = await OpenReaderAsync(
            sourcePath,
            configuration.Encoding,
            cancellationToken
        );

        if (configuration.Encoding == CsvFileEncoding.Utf8
            && configuration.SkipLeadingLines == 0)
        {
            return new CsvUtf8Source(sourcePath);
        }

        var destinationPath = Path.Combine(workspacePath, "utf8.csv");

        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

        await using var writer = new CsvUtf8Writer(destination, writePreamble);
        var chars = new char[64 * 1024];
        var remainingLines = configuration.SkipLeadingLines;
        var skipLf = false;
        var hasContent = false;

        int read;

        while ((read = await reader.ReadAsync(chars.AsMemory(), cancellationToken)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var start = 0;

            while (start < read && (remainingLines > 0 || skipLf))
            {
                var character = chars[start];

                if (skipLf)
                {
                    skipLf = false;

                    if (character == '\n')
                    {
                        start++;
                        continue;
                    }
                }

                if (remainingLines == 0)
                {
                    break;
                }

                start++;

                if (character is '\r' or '\n')
                {
                    remainingLines--;
                    skipLf = character == '\r';
                }
            }

            if (start < read)
            {
                hasContent = true;
                await writer.WriteAsync(chars.AsMemory(start, read - start), cancellationToken);
            }
        }

        if (configuration.SkipLeadingLines > 0 && !hasContent)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "No content remains after skipping the selected leading lines."
            );
        }

        await writer.FlushAsync(cancellationToken);

        return new CsvUtf8Source(destinationPath, writer.HasGeneratedPreamble);
    }

    private static Encoding GetEncoding(CsvFileEncoding encoding)
    {
        return encoding switch
        {
            CsvFileEncoding.Utf8 => StrictUtf8,
            CsvFileEncoding.Utf16Le => new UnicodeEncoding(false, false, true),
            CsvFileEncoding.Utf16Be => new UnicodeEncoding(true, false, true),
            CsvFileEncoding.Windows1250 => GetCodePage(1250),
            CsvFileEncoding.Windows1252 => GetCodePage(1252),
            _ => throw new CsvPreviewException(
                CsvPreviewFailure.UnsupportedEncoding,
                "Unsupported text encoding."
            )
        };
    }

    private static Encoding GetCodePage(int codePage)
    {
        return CodePagesEncodingProvider.Instance.GetEncoding(
            codePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback
        )!;
    }

    private static CsvFileEncoding? DetectBom(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 })
            || prefix.StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.UnsupportedEncoding,
                "UTF-32 files are not supported. Select or convert to a supported encoding."
            );
        }

        if (prefix.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            return CsvFileEncoding.Utf8;
        }

        if (prefix.StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            return CsvFileEncoding.Utf16Le;
        }

        if (prefix.StartsWith(new byte[] { 0xFE, 0xFF }))
        {
            return CsvFileEncoding.Utf16Be;
        }

        return null;
    }
}
