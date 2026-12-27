using System.Text;
using System.Text.Unicode;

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

    public static async Task<(CsvFileEncoding Encoding, bool HasQuotes)> DetectAsync(
        string sourcePath,
        CancellationToken cancellationToken,
        bool requireUtf8 = false)
    {
        await using var stream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, DetectionBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[DetectionBytes];
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        var bom = DetectBom(buffer.AsSpan(0, count));
        if (bom is not null && bom != CsvFileEncoding.Utf8)
        {
            if (requireUtf8)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.UnsupportedEncoding, $"The file has a {bom} BOM. Select the matching encoding.");
            }

            return (bom.Value, true);
        }

        if (!requireUtf8 && bom is null && DetectUtf16(buffer.AsSpan(0, count)) is { } utf16)
        {
            return (utf16, true);
        }

        var decoder = StrictUtf8.GetDecoder();
        var chars = new char[DetectionBytes + 1];
        var useDecoder = false;
        var hasQuotes = false;
        long offset = 0;
        long? nonAsciiOffset = null;
        while (true)
        {
            try
            {
                var bytes = buffer.AsSpan(0, count);
                if (nonAsciiOffset is null && bytes.ContainsAnyInRange((byte)128, byte.MaxValue))
                {
                    nonAsciiOffset = offset;
                }

                if (useDecoder || !Utf8.IsValid(bytes))
                {
                    decoder.GetChars(buffer, 0, count, chars, 0, flush: count == 0);
                    // An incomplete sequence can span two buffers. Once the decoder
                    // is in use, keep its state until the end of the stream.
                    useDecoder = true;
                }
            }
            catch (DecoderFallbackException exception)
            {
                if (requireUtf8 || bom is not null)
                {
                    throw new CsvPreviewException(
                        CsvPreviewFailure.InvalidCsv,
                        $"Invalid UTF-8 at byte {offset + exception.Index + 1}. Check the encoding or repair the source."
                    );
                }

                stream.Position = nonAsciiOffset ?? 0;
                return (await DetectCodePageAsync(stream, buffer, cancellationToken), true);
            }

            if (count == 0)
            {
                return (CsvFileEncoding.Utf8, hasQuotes);
            }

            hasQuotes |= buffer.AsSpan(0, count).IndexOfAny((byte)'"', (byte)'\'') >= 0;
            offset += count;
            count = await stream.ReadAsync(buffer, cancellationToken);
        }
    }

    private static CsvFileEncoding? DetectUtf16(ReadOnlySpan<byte> prefix)
    {
        var pairs = Math.Min(prefix.Length / 2, 1024);
        var even = 0;
        var odd = 0;
        for (var index = 0; index < pairs; index++)
        {
            if (prefix[2 * index] == 0)
            {
                even++;
            }

            if (prefix[2 * index + 1] == 0)
            {
                odd++;
            }
        }

        if (pairs < 4)
        {
            return null;
        }

        if (odd * 2 >= pairs && even * 10 <= pairs)
        {
            return CsvFileEncoding.Utf16Le;
        }

        if (even * 2 >= pairs && odd * 10 <= pairs)
        {
            return CsvFileEncoding.Utf16Be;
        }

        return null;
    }

    private static async Task<CsvFileEncoding> DetectCodePageAsync(
        FileStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        // Both candidate encodings are single-byte. Compare actual characters, including bytes after the sample.
        var central = GetEncoding(CsvFileEncoding.Windows1250);
        var western = GetEncoding(CsvFileEncoding.Windows1252);
        var first = new char[buffer.Length];
        var second = new char[buffer.Length];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            central.GetChars(buffer, 0, count, first, 0);
            western.GetChars(buffer, 0, count, second, 0);
            if (first.AsSpan(0, count).SequenceEqual(second.AsSpan(0, count)))
            {
                continue;
            }

            var index = 0;
            while (first[index] == second[index])
            {
                index++;
            }

            var start = Math.Max(index - 64, 0);
            var length = Math.Min(count - start, 160);
            throw new CsvPreviewException(
                CsvPreviewFailure.AmbiguousEncoding,
                "The file is not UTF-8. These encodings produce different text. Choose the correct version.",
                alternatives:
                [
                    new(CsvFileEncoding.Windows1250, new string(first, start, length)),
                    new(CsvFileEncoding.Windows1252, new string(second, start, length))
                ]
            );
        }

        return CsvFileEncoding.Windows1250;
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
