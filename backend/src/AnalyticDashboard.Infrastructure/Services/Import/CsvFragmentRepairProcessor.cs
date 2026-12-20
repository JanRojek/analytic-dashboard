using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvFragmentRepairProcessor
{
    private const int BufferSize = 64 * 1024;
    private const long MaxOutputBytes = 4L * 1024 * 1024 * 1024;

    public static async Task<CsvUtf8Source> ApplyAsync(
        CsvUtf8Source source,
        string workspacePath,
        IReadOnlyList<CsvFragmentCorrection> corrections,
        CancellationToken cancellationToken,
        bool writePreamble)
    {
        if (corrections.Count == 0)
        {
            return source;
        }

        try
        {
            return await ApplyCoreAsync(
                source.Path,
                workspacePath,
                corrections,
                cancellationToken,
                writePreamble
            );
        }
        catch (EncoderFallbackException)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "A fragment correction contains invalid Unicode or splits a Unicode character."
            );
        }
    }

    private static async Task<CsvUtf8Source> ApplyCoreAsync(
        string sourcePath,
        string workspacePath,
        IReadOnlyList<CsvFragmentCorrection> corrections,
        CancellationToken cancellationToken,
        bool writePreamble)
    {
        var strictUtf8 = new UTF8Encoding(false, true);

        foreach (var correction in corrections)
        {
            _ = strictUtf8.GetByteCount(correction.OriginalText);
            _ = strictUtf8.GetByteCount(correction.Replacement);
        }

        var destinationPath = Path.Combine(workspacePath, "fragment-repaired.csv");

        using var source = new StreamReader(
            sourcePath,
            new UTF8Encoding(true, true),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: BufferSize
        );

        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

        await using var writer = new CsvUtf8Writer(destination, writePreamble);
        var buffer = new char[BufferSize];
        var offset = 0L;

        foreach (var correction in corrections)
        {
            while (offset < correction.Offset)
            {
                var count = (int)Math.Min(buffer.Length, correction.Offset - offset);
                var read = await source.ReadAsync(buffer.AsMemory(0, count), cancellationToken);

                if (read == 0)
                {
                    throw SourceMismatch(correction.Offset);
                }

                await writer.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                offset += read;
                CheckOutputSize();
            }

            var length = correction.OriginalText.Length;
            var matched = await source.ReadBlockAsync(buffer.AsMemory(0, length), cancellationToken);

            if (matched != length
                || !buffer.AsSpan(0, length).SequenceEqual(correction.OriginalText.AsSpan()))
            {
                throw SourceMismatch(correction.Offset);
            }

            await writer.WriteAsync(correction.Replacement.AsMemory(), cancellationToken);
            offset += length;
            CheckOutputSize();
        }

        int remaining;

        while ((remaining = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            await writer.WriteAsync(buffer.AsMemory(0, remaining), cancellationToken);
            CheckOutputSize();
        }

        await writer.FlushAsync(cancellationToken);
        CheckOutputSize();

        return new CsvUtf8Source(destinationPath, writer.HasGeneratedPreamble);

        void CheckOutputSize()
        {
            if (destination.Position > MaxOutputBytes)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The fragment-repaired source exceeds the 4 GiB temporary output limit."
                );
            }
        }
    }

    private static CsvPreviewException SourceMismatch(long offset)
    {
        return new CsvPreviewException(
            CsvPreviewFailure.InvalidCsv,
            $"The original text at fragment offset {offset} no longer matches the correction."
        );
    }
}
