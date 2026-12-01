using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvRepairProcessor
{
    private const long MaxRepairedBytes = 4L * 1024 * 1024 * 1024;

    private const int BufferSize = 64 * 1024;

    public static async Task<CsvPreparedSource> PrepareAsync(
        string utf8Path,
        string workspacePath,
        CsvImportPlan plan,
        CancellationToken cancellationToken)
    {
        var diagnostics = await CsvStructureInspector.InspectAsync(
            utf8Path,
            plan,
            cancellationToken
        );

        var options = plan.RepairOptions;

        var summary = new CsvRepairSummary(
            options.PadMissingTrailingFields ? diagnostics.MissingDataRecordCount : 0,
            options.PadMissingTrailingFields ? diagnostics.MissingDataFieldCount : 0,
            options.TrimExtraEmptyTrailingFields ? diagnostics.TrimmableExtraFieldRecordCount : 0,
            options.TrimExtraEmptyTrailingFields ? diagnostics.TrimmableExtraFieldCount : 0,
            options.SkipBlankRecords ? diagnostics.BlankDataRecordCount : 0,
            options.SkipRepeatedHeaders ? diagnostics.RepeatedHeaderRecordCount : 0
        );

        if (!diagnostics.IsComplete || diagnostics.HasUncertainRecordBoundaries
            || diagnostics.HeaderHasIssues || diagnostics.CompletedRecordCount == 0
            || diagnostics.MissingFieldRecordCount != summary.PaddedRecordCount
            || diagnostics.ExtraFieldRecordCount != summary.TrimmedRecordCount
            || diagnostics.BlankRecordCount != summary.SkippedBlankRecordCount)
        {
            throw new CsvStructuralValidationException(diagnostics);
        }

        var expectedRows = diagnostics.CompletedRecordCount
            - (plan.Configuration.HasHeader ? 1 : 0)
            - summary.SkippedRecordCount;

        if (expectedRows < 0 || expectedRows > int.MaxValue)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The dataset exceeds the supported row count."
            );
        }

        if (!plan.Configuration.HasHeader && expectedRows == 0)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The selected repairs would remove every source record."
            );
        }

        if (!summary.HasChanges)
        {
            return new CsvPreparedSource(utf8Path, diagnostics, summary, expectedRows);
        }

        var repairedPath = Path.Combine(workspacePath, "repaired.csv");

        await WriteRepairedAsync(
            utf8Path,
            repairedPath,
            plan,
            diagnostics,
            cancellationToken
        );

        var repairedDiagnostics = await CsvStructureInspector.InspectAsync(
            repairedPath,
            plan,
            cancellationToken
        );

        if (!repairedDiagnostics.IsComplete || repairedDiagnostics.HasIssues
            || repairedDiagnostics.CompletedRecordCount
                != expectedRows + (plan.Configuration.HasHeader ? 1 : 0))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The repaired CSV did not pass independent structural verification."
            );
        }

        return new CsvPreparedSource(repairedPath, diagnostics, summary, expectedRows);
    }

    private static async Task WriteRepairedAsync(
        string sourcePath,
        string repairedPath,
        CsvImportPlan plan,
        CsvStructuralDiagnostics originalDiagnostics,
        CancellationToken cancellationToken)
    {
        using var source = new StreamReader(
            sourcePath,
            new UTF8Encoding(true, true),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: BufferSize
        );

        await using var destination = new FileStream(
            repairedPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: BufferSize,
            FileOptions.SequentialScan
        );

        using var writer = new StreamWriter(
            destination,
            new UTF8Encoding(false, true),
            bufferSize: BufferSize,
            leaveOpen: true
        );

        var buffer = new char[BufferSize];
        var options = plan.RepairOptions;
        var expectedFields = plan.Columns.Count;

        long paddedRecords = 0;
        long paddedFields = 0;
        long trimmedRecords = 0;
        long trimmedFields = 0;
        long skippedBlankRecords = 0;
        long skippedHeaders = 0;

        var replay = await CsvStructureInspector.InspectAsync(
            sourcePath,
            plan,
            cancellationToken,
            CopyRecord
        );

        cancellationToken.ThrowIfCancellationRequested();

        if (!replay.IsComplete || source.Peek() != -1
            || replay.CompletedRecordCount != originalDiagnostics.CompletedRecordCount
            || paddedRecords != (options.PadMissingTrailingFields ? originalDiagnostics.MissingDataRecordCount : 0)
            || paddedFields != (options.PadMissingTrailingFields ? originalDiagnostics.MissingDataFieldCount : 0)
            || trimmedRecords != (options.TrimExtraEmptyTrailingFields ? originalDiagnostics.TrimmableExtraFieldRecordCount : 0)
            || trimmedFields != (options.TrimExtraEmptyTrailingFields ? originalDiagnostics.TrimmableExtraFieldCount : 0)
            || skippedBlankRecords != (options.SkipBlankRecords ? originalDiagnostics.BlankDataRecordCount : 0)
            || skippedHeaders != (options.SkipRepeatedHeaders ? originalDiagnostics.RepeatedHeaderRecordCount : 0))
        {
            throw SourceMismatch();
        }

        await writer.FlushAsync(cancellationToken);
        CheckOutputSize();

        void CopyRecord(CsvRecordInfo record)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var isHeader = plan.Configuration.HasHeader && record.RecordNumber == 1;
            var skip = false;
            var trim = 0L;
            var pad = 0L;

            if (!isHeader)
            {
                if (record.IsBlank && options.SkipBlankRecords)
                {
                    skip = true;
                    skippedBlankRecords++;
                }
                else if (record.IsRepeatedHeader && options.SkipRepeatedHeaders)
                {
                    skip = true;
                    skippedHeaders++;
                }
                else if (!record.IsBlank && record.FieldCount < expectedFields
                    && options.PadMissingTrailingFields)
                {
                    pad = expectedFields - record.FieldCount;
                    paddedRecords++;
                    paddedFields += pad;
                }
                else if (record.FieldCount > expectedFields
                    && record.LastNonEmptyField <= expectedFields
                    && options.TrimExtraEmptyTrailingFields)
                {
                    trim = record.FieldCount - expectedFields;
                    trimmedRecords++;
                    trimmedFields += trim;
                }
            }

            CopyCharacters(record.ContentLength - trim, write: !skip);
            CopyCharacters(trim, write: false);

            for (var index = 0L; index < pad; index++)
            {
                writer.Write(plan.Configuration.Delimiter);
            }

            if (record.Terminator is char terminator)
            {
                if (source.Read() != terminator)
                {
                    throw SourceMismatch();
                }

                if (!skip)
                {
                    writer.Write(terminator);
                }

                if (terminator == '\r' && source.Peek() == '\n')
                {
                    source.Read();

                    if (!skip)
                    {
                        writer.Write('\n');
                    }
                }
            }

            CheckOutputSize();
        }

        void CopyCharacters(long count, bool write)
        {
            while (count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = source.Read(buffer, 0, (int)Math.Min(count, buffer.Length));

                if (read == 0)
                {
                    throw SourceMismatch();
                }

                if (write)
                {
                    writer.Write(buffer, 0, read);
                    CheckOutputSize();
                }

                count -= read;
            }
        }

        void CheckOutputSize()
        {
            if (destination.Position > MaxRepairedBytes)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    "The repaired CSV would exceed the 4 GiB temporary output limit."
                );
            }
        }
    }

    private static CsvPreviewException SourceMismatch()
    {
        return new CsvPreviewException(
            CsvPreviewFailure.InvalidCsv,
            "The CSV source changed or did not match its inspected record boundaries."
        );
    }
}
